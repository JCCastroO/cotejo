using Microsoft.AspNetCore.Authorization;

namespace Cotejo.Api.Authentication;

/// <summary>
/// Requires exactly one valid <c>tenant_id</c> claim (ADR-0011 section 2). On failure the handler records the
/// <c>auth.tenant_missing</c> or <c>auth.tenant_invalid</c> code as the failure reason; the claim value is
/// never copied into it.
/// </summary>
internal sealed class TenantRequirement : IAuthorizationRequirement;

internal sealed class TenantRequirementHandler : AuthorizationHandler<TenantRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, TenantRequirement requirement)
    {
        switch (TenantClaim.Read(context.User))
        {
            case TenantClaimResult.Valid:
                context.Succeed(requirement);
                break;
            case TenantClaimResult.Missing:
                context.Fail(new AuthorizationFailureReason(this, AuthErrorCodes.TenantMissing));
                break;
            default:
                context.Fail(new AuthorizationFailureReason(this, AuthErrorCodes.TenantInvalid));
                break;
        }

        return Task.CompletedTask;
    }
}
