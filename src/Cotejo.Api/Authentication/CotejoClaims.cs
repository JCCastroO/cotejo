namespace Cotejo.Api.Authentication;

/// <summary>Claim names and values of the token contract (ADR-0011 section 2).</summary>
internal static class CotejoClaims
{
    public const string TenantId = "tenant_id";

    public const string PrincipalType = "principal_type";

    public const string Roles = "roles";

    public const string UserPrincipal = "user";

    public const string ServicePrincipal = "service";
}
