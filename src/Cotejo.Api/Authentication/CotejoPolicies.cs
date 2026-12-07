namespace Cotejo.Api.Authentication;

/// <summary>
/// The <c>cotejo-api</c> client roles and the policies (ADR-0011 section 4, ADR-0014 section 1). An endpoint declares
/// <c>RequireAuthorization(CotejoPolicies.Viewer)</c> and so on; every tenant policy also includes
/// <see cref="TenantPrincipal"/>. Platform endpoints live only under <c>/api/v1/platform</c>, in one route group with
/// <see cref="PlatformAdmin"/>. No endpoint accepts both kinds of principal.
/// </summary>
internal static class CotejoPolicies
{
    public const string Viewer = "viewer";

    public const string Analyst = "analyst";

    public const string TenantAdmin = "tenant-admin";

    public const string Integration = "integration";

    /// <summary>The <c>cotejo-api</c> client role of back-office systems (ADR-0014 section 1). Not a policy name.</summary>
    public const string PlatformAdminRole = "platform-admin";

    /// <summary>
    /// Self-service API credentials (ADR-0011 A6, ADR-0013 section 8): a <c>user</c> principal with <c>tenant-admin</c>.
    /// A service token is refused as <c>auth.forbidden</c>.
    /// </summary>
    public const string ApiCredentialsAdmin = "api-credentials-admin";

    /// <summary>
    /// The fallback and default policy: authenticated, <c>user</c> or <c>service</c>, with a resolved tenant
    /// (ADR-0014 section 1). Every tenant role policy includes it.
    /// </summary>
    public const string TenantPrincipal = "TenantPrincipal";

    /// <summary>
    /// <c>principal_type = platform</c> and the role <c>platform-admin</c> (ADR-0014 section 1). Applied to the
    /// <c>/api/v1/platform</c> route group only.
    /// </summary>
    public const string PlatformAdmin = "PlatformAdmin";
}
