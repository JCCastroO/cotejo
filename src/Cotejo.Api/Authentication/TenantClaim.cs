using System.Security.Claims;

namespace Cotejo.Api.Authentication;

internal enum TenantClaimResult
{
    Valid,
    Missing,
    Invalid,
}

/// <summary>
/// Reads the caller's tenant from the validated principal and from nowhere else: never the route, a header, the
/// query or the body (ADR-0011 section 2). The claim must be one string in <c>D</c> format that is not
/// <see cref="Guid.Empty"/>; an array or a repeated claim is invalid (v1: one login, one tenant).
/// </summary>
internal static class TenantClaim
{
    public static TenantClaimResult Read(ClaimsPrincipal user) => Read(user, out _);

    public static TenantClaimResult Read(ClaimsPrincipal user, out Guid tenantId)
    {
        ArgumentNullException.ThrowIfNull(user);
        tenantId = Guid.Empty;

        var claims = user.FindAll(CotejoClaims.TenantId).ToList();
        if (claims.Count == 0)
        {
            return TenantClaimResult.Missing;
        }

        if (claims.Count > 1
            || !Guid.TryParseExact(claims[0].Value, "D", out var parsed)
            || parsed == Guid.Empty)
        {
            return TenantClaimResult.Invalid;
        }

        tenantId = parsed;
        return TenantClaimResult.Valid;
    }
}
