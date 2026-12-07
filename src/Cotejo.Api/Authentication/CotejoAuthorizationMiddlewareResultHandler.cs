using Cotejo.Api.Http;
using Cotejo.Application.Abstractions.MultiTenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Cotejo.Api.Authentication;

/// <summary>
/// The edge step of ADR-0011 section 2 and ADR-0012 section 1. It runs after the policy was evaluated and before
/// the endpoint, so a request never reaches a handler without a resolved tenant:
/// a forbidden outcome is written as 403 with the specific code of the failed claim check (tenant, then principal
/// type, then <c>auth.forbidden</c>); a successful outcome of a policy that has a <see cref="TenantRequirement"/>
/// fills <see cref="ITenantContextSetter"/> from the validated claim. Everything else (401) takes the default path.
/// </summary>
internal sealed class CotejoAuthorizationMiddlewareResultHandler : IAuthorizationMiddlewareResultHandler
{
    // Order of ADR-0011 section 2 "Claim outcomes".
    private static readonly string[] CodePrecedence =
    [
        AuthErrorCodes.TenantMissing,
        AuthErrorCodes.TenantInvalid,
        AuthErrorCodes.PrincipalInvalid,
    ];

    private readonly Microsoft.AspNetCore.Authorization.Policy.AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(
        RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(authorizeResult);

        if (authorizeResult.Forbidden)
        {
            return AuthProblemWriter.WriteForbiddenAsync(context, ForbiddenCode(authorizeResult));
        }

        if (authorizeResult.Succeeded && policy.Requirements.OfType<TenantRequirement>().Any())
        {
            // The requirement already proved the claim valid; read it again to get the id.
            if (TenantClaim.Read(context.User, out var tenantId) != TenantClaimResult.Valid)
            {
                throw new InvalidOperationException("The tenant requirement succeeded without a valid tenant claim.");
            }

            context.RequestServices.GetRequiredService<ITenantContextSetter>().Set(tenantId);
        }

        return _default.HandleAsync(next, context, policy, authorizeResult);
    }

    private static string ForbiddenCode(PolicyAuthorizationResult result)
    {
        var codes = result.AuthorizationFailure?.FailureReasons.Select(reason => reason.Message).ToHashSet()
            ?? [];

        return CodePrecedence.FirstOrDefault(codes.Contains) ?? AuthErrorCodes.Forbidden;
    }
}
