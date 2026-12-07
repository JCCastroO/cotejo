using Cotejo.Domain.Results;

namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>
/// Validation of the credential label (ADR-0013 section 6): required, 1-64 characters after trimming, from ASCII
/// letters, digits, space, <c>.</c>, <c>_</c> and <c>-</c>. The label is Personal data: it is never put in an error
/// message, log or span.
/// </summary>
public static class ApiCredentialLabel
{
    /// <summary>Error code of an invalid label.</summary>
    public const string InvalidCode = "api_credentials.label_invalid";

    /// <summary>Maximum length after trimming.</summary>
    public const int MaxLength = 64;

    /// <summary>Returns the trimmed label, or a Validation error.</summary>
    public static Result<string> Validate(string? label)
    {
        var trimmed = label?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaxLength || !trimmed.All(IsSafe))
        {
            return Error.Validation(
                InvalidCode,
                $"The label is required, up to {MaxLength} characters, and may contain only letters, digits, spaces, '.', '_' and '-'.");
        }

        return trimmed;
    }

    private static bool IsSafe(char c) =>
        c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or ' ' or '.' or '_' or '-';
}
