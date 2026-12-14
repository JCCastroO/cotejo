using Cotejo.Domain.Results;

namespace Cotejo.Application.Tenancy.ApiCredentials;

internal static class ApiCredentialErrors
{
    public const string NotFoundCode = "api_credentials.not_found";

    /// <summary>The one answer for an unknown, foreign, platform or malformed client id (ADR-0013 section 8).</summary>
    public static Error NotFound { get; } = Error.NotFound(NotFoundCode, "The credential was not found.");
}
