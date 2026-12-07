using Microsoft.AspNetCore.Authorization;

namespace Cotejo.Api.Authentication;

/// <summary>
/// Requires one <c>principal_type</c> claim that is exactly <c>user</c> or <c>service</c> and agrees with the
/// <c>roles</c> (ADR-0011 section 2): a <c>service</c> token carries <c>integration</c> and no other role, a
/// <c>user</c> token never carries <c>integration</c>. Failure code: <c>auth.principal_invalid</c>.
/// </summary>
internal sealed class PrincipalTypeRequirement : IAuthorizationRequirement;

internal sealed class PrincipalTypeRequirementHandler : AuthorizationHandler<PrincipalTypeRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PrincipalTypeRequirement requirement)
    {
        if (IsConsistent(context.User))
        {
            context.Succeed(requirement);
        }
        else
        {
            context.Fail(new AuthorizationFailureReason(this, AuthErrorCodes.PrincipalInvalid));
        }

        return Task.CompletedTask;
    }

    private static bool IsConsistent(System.Security.Claims.ClaimsPrincipal user)
    {
        var types = user.FindAll(CotejoClaims.PrincipalType).Select(claim => claim.Value).ToList();
        if (types.Count != 1)
        {
            return false;
        }

        var roles = user.FindAll(CotejoClaims.Roles).Select(claim => claim.Value).ToList();
        var integration = roles.Contains(CotejoPolicies.Integration, StringComparer.Ordinal);

        return types[0] switch
        {
            CotejoClaims.UserPrincipal => !integration,
            CotejoClaims.ServicePrincipal => integration && roles.All(role => role == CotejoPolicies.Integration),
            _ => false,
        };
    }
}
