namespace Cotejo.Api.Authentication;

/// <summary>
/// The <c>cotejo-api</c> client roles and the policy of the same name (ADR-0011 section 4). An endpoint declares
/// <c>RequireAuthorization(CotejoPolicies.Viewer)</c> and so on; each policy also needs a resolved tenant and a
/// valid principal type.
/// </summary>
internal static class CotejoPolicies
{
    public const string Viewer = "viewer";

    public const string Analyst = "analyst";

    public const string TenantAdmin = "tenant-admin";

    public const string Integration = "integration";

    /// <summary>
    /// Self-service API credentials (ADR-0011 A6, ADR-0013 section 8): a <c>user</c> principal with <c>tenant-admin</c>.
    /// A service token is refused as <c>auth.forbidden</c>.
    /// </summary>
    public const string ApiCredentialsAdmin = "api-credentials-admin";
}
