using System.Security.Claims;
using Cotejo.Application.Abstractions.MultiTenancy;

namespace Cotejo.Api.Authentication;

/// <summary>
/// The outcome of the claim checks of ADR-0014 section 1. On success <see cref="Kind"/> is set (and
/// <see cref="TenantId"/> for a tenant principal, never for a platform one); otherwise <see cref="FailureCode"/>
/// is one of the <c>auth.*</c> codes. No claim value is ever copied into it.
/// </summary>
internal readonly record struct PrincipalEvaluation(ActorKind? Kind, Guid TenantId, string? FailureCode, string Subject, string? ClientId)
{
    public bool Succeeded => Kind.HasValue;

    public static PrincipalEvaluation Failure(string code) => new(null, Guid.Empty, code, string.Empty, null);
}

/// <summary>
/// The check order of ADR-0014 section 1, which replaces ADR-0011 section 2: <c>principal_type</c> first, then the
/// claims that type requires.
/// <list type="table">
/// <item><term>user</term><description>one valid <c>tenant_id</c>; no <c>integration</c> or <c>platform-admin</c> role.</description></item>
/// <item><term>service</term><description>one valid <c>tenant_id</c>; the role <c>integration</c> and no other.</description></item>
/// <item><term>platform</term><description>the role <c>platform-admin</c> and no other; no <c>tenant_id</c> claim at all, not even an empty one.</description></item>
/// <item><term>missing, repeated or any other value</term><description><c>auth.principal_invalid</c>.</description></item>
/// </list>
/// Every kind also needs a <c>sub</c>, which fills <see cref="ICurrentActor"/>.
/// </summary>
internal static class PrincipalClaims
{
    public const string SubjectClaim = "sub";

    public const string AuthorizedPartyClaim = "azp";

    public static PrincipalEvaluation Evaluate(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);

        var types = user.FindAll(CotejoClaims.PrincipalType).Select(claim => claim.Value).ToList();
        if (types.Count != 1)
        {
            return PrincipalEvaluation.Failure(AuthErrorCodes.PrincipalInvalid);
        }

        var subjects = user.FindAll(SubjectClaim).Select(claim => claim.Value).ToList();
        if (subjects.Count != 1 || string.IsNullOrWhiteSpace(subjects[0]))
        {
            return PrincipalEvaluation.Failure(AuthErrorCodes.PrincipalInvalid);
        }

        var roles = user.FindAll(CotejoClaims.Roles).Select(claim => claim.Value).ToList();
        var clientId = user.FindAll(AuthorizedPartyClaim).Select(claim => claim.Value).FirstOrDefault();

        return types[0] switch
        {
            CotejoClaims.UserPrincipal => Tenant(user, ActorKind.User, subjects[0], clientId,
                roles.All(role => role != CotejoPolicies.Integration && role != CotejoPolicies.PlatformAdminRole)),
            CotejoClaims.ServicePrincipal => Tenant(user, ActorKind.Service, subjects[0], clientId,
                roles.Count > 0 && roles.All(role => role == CotejoPolicies.Integration)),
            CotejoClaims.PlatformPrincipal => Platform(user, subjects[0], clientId, roles),
            _ => PrincipalEvaluation.Failure(AuthErrorCodes.PrincipalInvalid),
        };
    }

    private static PrincipalEvaluation Tenant(
        ClaimsPrincipal user, ActorKind kind, string subject, string? clientId, bool rolesConsistent)
    {
        switch (TenantClaim.Read(user, out var tenantId))
        {
            case TenantClaimResult.Missing:
                return PrincipalEvaluation.Failure(AuthErrorCodes.TenantMissing);
            case TenantClaimResult.Invalid:
                return PrincipalEvaluation.Failure(AuthErrorCodes.TenantInvalid);
        }

        return rolesConsistent
            ? new PrincipalEvaluation(kind, tenantId, null, subject, clientId)
            : PrincipalEvaluation.Failure(AuthErrorCodes.PrincipalInvalid);
    }

    private static PrincipalEvaluation Platform(ClaimsPrincipal user, string subject, string? clientId, List<string> roles)
    {
        // A platform token belongs to no tenant: any tenant_id claim, even an empty one, is invalid.
        var consistent = !user.HasClaim(claim => claim.Type == CotejoClaims.TenantId)
            && roles.Count > 0
            && roles.All(role => role == CotejoPolicies.PlatformAdminRole);

        return consistent
            ? new PrincipalEvaluation(ActorKind.Platform, Guid.Empty, null, subject, clientId)
            : PrincipalEvaluation.Failure(AuthErrorCodes.PrincipalInvalid);
    }
}
