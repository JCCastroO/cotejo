using Microsoft.Extensions.Options;

namespace Cotejo.Api.Authentication;

/// <summary>
/// Startup check of <see cref="AuthenticationSettings"/>. Outside Development the authority and the audience
/// are required and <c>RequireHttpsMetadata</c> may not be <see langword="false"/>, so the app stops instead of
/// running with no or weakened validation. Development tolerates a missing authority (no Keycloak running).
/// Messages name keys only, never values.
/// </summary>
internal sealed class AuthenticationSettingsValidator(IHostEnvironment environment) : IValidateOptions<AuthenticationSettings>
{
    public ValidateOptionsResult Validate(string? name, AuthenticationSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        var development = environment.IsDevelopment();

        if (!string.IsNullOrWhiteSpace(options.Authority))
        {
            if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out _))
            {
                failures.Add($"{AuthenticationSettings.SectionName}:Authority must be an absolute URI.");
            }
        }
        else if (!development)
        {
            failures.Add($"{AuthenticationSettings.SectionName}:Authority is required outside Development.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience) && !development)
        {
            failures.Add($"{AuthenticationSettings.SectionName}:Audience is required outside Development.");
        }

        if (!options.RequireHttpsMetadata && !development)
        {
            failures.Add($"{AuthenticationSettings.SectionName}:RequireHttpsMetadata may be false in Development only.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
