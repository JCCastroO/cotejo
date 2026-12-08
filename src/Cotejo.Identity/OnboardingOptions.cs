using Microsoft.Extensions.Options;

namespace Cotejo.Identity;

/// <summary>
/// Onboarding settings, bound from <c>Onboarding</c> (ADR-0014 section 7). The invite sender address is not here:
/// it is the realm's SMTP <c>from</c> address.
/// </summary>
public sealed class OnboardingOptions
{
    public const string SectionName = "Onboarding";

    /// <summary>How long the invite link (set password and verify e-mail) is valid. Default 72 hours.</summary>
    public TimeSpan InviteLinkLifetime { get; set; } = TimeSpan.FromHours(72);
}

internal sealed class OnboardingOptionsValidator : IValidateOptions<OnboardingOptions>
{
    public ValidateOptionsResult Validate(string? name, OnboardingOptions options) =>
        options.InviteLinkLifetime >= TimeSpan.FromMinutes(1) && options.InviteLinkLifetime <= TimeSpan.FromDays(30)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("Onboarding:InviteLinkLifetime must be between 00:01:00 and 30.00:00:00.");
}
