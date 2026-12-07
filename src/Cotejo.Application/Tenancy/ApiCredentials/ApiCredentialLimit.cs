namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>
/// The per-tenant limit of API credentials (ADR-0013 section 5), from <c>ApiCredentials:MaxPerTenant</c> (default 10,
/// valid range 1-100). Registered as a singleton by the Api.
/// </summary>
/// <param name="MaxPerTenant">How many credentials one tenant may hold.</param>
public sealed record ApiCredentialLimit(int MaxPerTenant)
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "ApiCredentials";

    /// <summary>The default limit.</summary>
    public const int DefaultMaxPerTenant = 10;

    /// <summary>Lowest valid limit.</summary>
    public const int MinAllowed = 1;

    /// <summary>Highest valid limit.</summary>
    public const int MaxAllowed = 100;

    /// <summary>The limit with its default value.</summary>
    public static ApiCredentialLimit Default { get; } = new(DefaultMaxPerTenant);

    /// <summary>Whether <paramref name="value"/> is within the valid range.</summary>
    public static bool IsValid(int value) => value is >= MinAllowed and <= MaxAllowed;
}
