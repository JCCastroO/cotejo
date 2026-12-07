namespace Cotejo.Api.Authentication;

/// <summary>
/// The <c>Authentication</c> configuration section (ADR-0011 section 9). Authority is the exact token issuer,
/// <c>{keycloak-base-url}/realms/cotejo</c>; the AppHost supplies it as <c>Authentication__Authority</c>.
/// </summary>
internal sealed class AuthenticationSettings
{
    public const string SectionName = "Authentication";

    /// <summary>Audience every access token must contain (ADR-0011 section 2).</summary>
    public const string ExpectedAudience = "cotejo-api";

    public string? Authority { get; set; }

    public string? Audience { get; set; }

    /// <summary>Defaults to <see langword="true"/>; <see langword="false"/> is accepted in Development only.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;
}
