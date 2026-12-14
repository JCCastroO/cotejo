using Cotejo.Api.Http;
using Cotejo.Application.Abstractions.MultiTenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Cotejo.Api.Authentication;

/// <summary>
/// The edge step of ADR-0011 section 2, ADR-0012 section 1 and ADR-0014 sections 1 and 2. It runs after the policy
/// was evaluated and before the endpoint, so a request never reaches a handler without its caller resolved:
/// a forbidden outcome is written as 403 with the code of the failed claim check (<c>auth.tenant_missing</c>,
/// <c>auth.tenant_invalid</c>, <c>auth.principal_invalid</c>, else <c>auth.forbidden</c>); a successful outcome of a
/// policy with a <see cref="TenantPrincipalRequirement"/> fills <see cref="ITenantContextSetter"/> and
/// <see cref="ICurrentActorSetter"/> from the validated claims; one with a <see cref="PlatformPrincipalRequirement"/>
/// fills the actor only, and the tenant context stays unset so reading it throws. A tenant principal first goes through
/// <see cref="ITenantResolver"/> (issue #136): an unknown, pending or suspended tenant is 403 <c>auth.tenant_inactive</c>,
/// an unreadable registry is 503, and no handler runs. Everything else (401) takes the
/// default path.
/// </summary>
internal sealed class CotejoAuthorizationMiddlewareResultHandler : IAuthorizationMiddlewareResultHandler
{
    private static readonly string[] Codes =
    [
        AuthErrorCodes.TenantMissing,
        AuthErrorCodes.TenantInvalid,
        AuthErrorCodes.PrincipalInvalid,
    ];

    private readonly Microsoft.AspNetCore.Authorization.Policy.AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(
        RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(authorizeResult);

        if (authorizeResult.Forbidden)
        {
            await AuthProblemWriter.WriteForbiddenAsync(context, ForbiddenCode(authorizeResult));
            return;
        }

        if (authorizeResult.Succeeded)
        {
            var tenantPrincipal = policy.Requirements.OfType<TenantPrincipalRequirement>().Any();
            var platformPrincipal = policy.Requirements.OfType<PlatformPrincipalRequirement>().Any();
            if (tenantPrincipal || platformPrincipal)
            {
                if (!await FillAsync(context, platformPrincipal))
                {
                    return;
                }
            }
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }

    private static async Task<bool> FillAsync(HttpContext context, bool platform)
    {
        // The requirement already proved the claims valid; evaluate them again to get the values.
        var evaluation = PrincipalClaims.Evaluate(context.User);
        if (!evaluation.Succeeded || (evaluation.Kind == ActorKind.Platform) != platform)
        {
            throw new InvalidOperationException("The principal requirement succeeded without valid principal claims.");
        }

        var services = context.RequestServices;
        services.GetRequiredService<ICurrentActorSetter>().Set(evaluation.Kind!.Value, evaluation.Subject, evaluation.ClientId);
        if (platform)
        {
            return true;
        }

        // The one tenant-resolution seam (ADR-0012 section 1): the token's tenant must be an active Tenant (#136).
        var resolved = await services.GetRequiredService<ITenantResolver>()
            .ResolveAsync(evaluation.TenantId, evaluation.Kind.Value, context.RequestAborted);
        if (resolved.IsFailure)
        {
            await AuthProblemWriter.WriteTenantResolutionFailureAsync(context, resolved.Error);
            return false;
        }

        services.GetRequiredService<ITenantContextSetter>().Set(resolved.Value);
        return true;
    }

    private static string ForbiddenCode(PolicyAuthorizationResult result)
    {
        var messages = result.AuthorizationFailure?.FailureReasons.Select(reason => reason.Message).ToHashSet()
            ?? [];

        return Codes.FirstOrDefault(messages.Contains) ?? AuthErrorCodes.Forbidden;
    }
}
