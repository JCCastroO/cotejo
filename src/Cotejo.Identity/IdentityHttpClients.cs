namespace Cotejo.Identity;

/// <summary>Names of the <c>HttpClient</c>s of this project (also the keys of the resilience pipelines).</summary>
internal static class IdentityHttpClients
{
    /// <summary>The Admin API client. The same prefix is used by the token client so one log filter covers both.</summary>
    public const string AdminApi = "cotejo-identity";

    /// <summary>The Admin API client that calls as the onboarding client (ADR-0014 section 6). Shares the <see cref="AdminApi"/> prefix.</summary>
    public const string OnboardingAdminApi = "cotejo-identity-onboarding";

    /// <summary>The token endpoint client used by the Admin API token providers.</summary>
    public const string Token = "cotejo-identity-token";
}
