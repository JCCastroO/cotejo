using System.Security.Cryptography;
using System.Text;
using Cotejo.Domain.Results;

namespace Cotejo.Domain.Tenancy;

/// <summary>
/// SHA-256 of the canonical onboarding request (ADR-0014 section 5): all five fields trimmed, the CNPJ normalized and
/// the e-mail lower-cased. It is the only trace of the request that is stored, so it holds no readable Personal data.
/// </summary>
/// <remarks>
/// Each field is written as its UTF-8 length, a separator and its bytes, so two different field splits never produce
/// the same input. The value is 64 lower-case hexadecimal characters.
/// </remarks>
public sealed record OnboardingRequestHash
{
    /// <summary>Error code of a stored hash that is not 64 hexadecimal characters.</summary>
    public const string InvalidCode = "onboarding.request_hash_invalid";

    /// <summary>Length of the hexadecimal value.</summary>
    public const int Length = 64;

    private OnboardingRequestHash(string value) => Value = value;

    /// <summary>The 64 lower-case hexadecimal characters.</summary>
    public string Value { get; }

    /// <summary>Hashes the five request fields after canonicalizing them. The CNPJ is already normalized.</summary>
    public static OnboardingRequestHash Compute(
        string? legalName,
        Cnpj cnpj,
        string? adminEmail,
        string? adminFirstName,
        string? adminLastName)
    {
        ArgumentNullException.ThrowIfNull(cnpj);

        using var buffer = new MemoryStream();
        Append(buffer, legalName?.Trim() ?? string.Empty);
        Append(buffer, cnpj.Value);
        Append(buffer, (adminEmail?.Trim() ?? string.Empty).ToLowerInvariant());
        Append(buffer, adminFirstName?.Trim() ?? string.Empty);
        Append(buffer, adminLastName?.Trim() ?? string.Empty);

        return new OnboardingRequestHash(Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray())));
    }

    /// <summary>Rebuilds a hash from its stored value; a <see cref="ErrorKind.Validation"/> error when it is malformed.</summary>
    public static Result<OnboardingRequestHash> FromStored(string? value)
    {
        if (value is not { Length: Length } || !value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            return Error.Validation(InvalidCode, "The request hash must have 64 lower-case hexadecimal characters.");
        }

        return new OnboardingRequestHash(value);
    }

    /// <summary>The hash is not secret, but it is never printed by accident.</summary>
    public override string ToString() => nameof(OnboardingRequestHash);

    private static void Append(MemoryStream buffer, string field)
    {
        var bytes = Encoding.UTF8.GetBytes(field);
        buffer.Write(Encoding.ASCII.GetBytes(bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":"));
        buffer.Write(bytes);
    }
}
