using Microsoft.Extensions.Options;

namespace Cotejo.Identity;

/// <summary>
/// Settings of the Keycloak Admin API adapter, bound from <c>Identity</c>. The AppHost injects
/// <c>Identity__BaseAddress</c> and <c>Identity__ProvisionerClientSecret</c> (a secret parameter, never a literal).
/// </summary>
public sealed class IdentityOptions
{
    public const string SectionName = "Identity";

    /// <summary>Keycloak base address, e.g. <c>https://keycloak:8443</c> (no realm path).</summary>
    public Uri? BaseAddress { get; set; }

    /// <summary>The realm the provisioner manages (ADR-0011: a single realm).</summary>
    public string Realm { get; set; } = "cotejo";

    /// <summary>The provisioner client (ADR-0011 section 5).</summary>
    public string ProvisionerClientId { get; set; } = "cotejo-provisioner";

    /// <summary>The provisioner client secret. Never logged, never in an error message.</summary>
    public string? ProvisionerClientSecret { get; set; }

    /// <summary>The onboarding client (ADR-0014 section 6): user management only.</summary>
    public string OnboardingClientId { get; set; } = "cotejo-onboarding";

    /// <summary>The onboarding client secret. Never logged. Required only when onboarding calls are made.</summary>
    public string? OnboardingClientSecret { get; set; }

    /// <summary>Seconds before <c>expires_in</c> at which the cached token is refreshed.</summary>
    public int TokenRefreshSkewSeconds { get; set; } = 30;
}

internal sealed class IdentityOptionsValidator : IValidateOptions<IdentityOptions>
{
    public ValidateOptionsResult Validate(string? name, IdentityOptions options)
    {
        var failures = new List<string>();

        if (options.BaseAddress is null || !options.BaseAddress.IsAbsoluteUri)
        {
            failures.Add("Identity:BaseAddress must be an absolute URI.");
        }

        if (string.IsNullOrWhiteSpace(options.Realm))
        {
            failures.Add("Identity:Realm is required.");
        }

        if (string.IsNullOrWhiteSpace(options.ProvisionerClientId))
        {
            failures.Add("Identity:ProvisionerClientId is required.");
        }

        if (string.IsNullOrWhiteSpace(options.ProvisionerClientSecret))
        {
            failures.Add("Identity:ProvisionerClientSecret is required (AppHost secret parameter).");
        }

        if (options.TokenRefreshSkewSeconds is < 0 or > 240)
        {
            failures.Add("Identity:TokenRefreshSkewSeconds must be between 0 and 240.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
