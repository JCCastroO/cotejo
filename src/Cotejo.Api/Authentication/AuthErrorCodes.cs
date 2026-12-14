namespace Cotejo.Api.Authentication;

/// <summary>
/// <c>code</c> extension of the 401/403 ProblemDetails (ADR-0011 section 2). Authentication has no
/// <c>ErrorKind</c> in ADR-0002: these are produced at the Api edge only.
/// </summary>
internal static class AuthErrorCodes
{
    public const string Unauthenticated = "auth.unauthenticated";

    public const string Forbidden = "auth.forbidden";

    public const string TenantMissing = "auth.tenant_missing";

    public const string TenantInvalid = "auth.tenant_invalid";

    public const string PrincipalInvalid = "auth.principal_invalid";

    public const string TenantInactive = "auth.tenant_inactive";

    public const string TenantRegistryUnavailable = "auth.tenant_registry_unavailable";
}
