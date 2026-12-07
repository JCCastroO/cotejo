using Cotejo.Application.Abstractions.MultiTenancy;
using Microsoft.AspNetCore.Authorization;

namespace Cotejo.Api.Authentication;

/// <summary>
/// Requires a tenant principal (ADR-0014 section 1): <c>principal_type</c> <c>user</c> or <c>service</c> that
/// passes <see cref="PrincipalClaims"/>, with a resolved tenant. A valid platform token is refused with
/// <c>auth.forbidden</c>. Failure codes: <c>auth.tenant_missing</c>, <c>auth.tenant_invalid</c>,
/// <c>auth.principal_invalid</c>.
/// </summary>
internal sealed class TenantPrincipalRequirement : IAuthorizationRequirement;

/// <summary>
/// Requires a platform principal (ADR-0014 section 1): <c>principal_type = platform</c>, the role
/// <c>platform-admin</c> and no <c>tenant_id</c>. A valid tenant token is refused with <c>auth.forbidden</c>.
/// </summary>
internal sealed class PlatformPrincipalRequirement : IAuthorizationRequirement;

internal sealed class TenantPrincipalRequirementHandler : AuthorizationHandler<TenantPrincipalRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, TenantPrincipalRequirement requirement)
    {
        var evaluation = PrincipalClaims.Evaluate(context.User);
        if (evaluation.Succeeded && evaluation.Kind != ActorKind.Platform)
        {
            context.Succeed(requirement);
        }
        else
        {
            Reject(context, evaluation);
        }

        return Task.CompletedTask;
    }

    private void Reject(AuthorizationHandlerContext context, PrincipalEvaluation evaluation)
    {
        // A valid platform token has no failure code: the 403 is the generic auth.forbidden.
        if (evaluation.FailureCode is null)
        {
            context.Fail();
        }
        else
        {
            context.Fail(new AuthorizationFailureReason(this, evaluation.FailureCode));
        }
    }
}

internal sealed class PlatformPrincipalRequirementHandler : AuthorizationHandler<PlatformPrincipalRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PlatformPrincipalRequirement requirement)
    {
        var evaluation = PrincipalClaims.Evaluate(context.User);
        if (evaluation.Kind == ActorKind.Platform)
        {
            context.Succeed(requirement);
        }
        else if (evaluation.FailureCode is null)
        {
            // A valid tenant token: not a platform caller.
            context.Fail();
        }
        else
        {
            context.Fail(new AuthorizationFailureReason(this, evaluation.FailureCode));
        }

        return Task.CompletedTask;
    }
}
