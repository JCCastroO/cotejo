using System.Security.Cryptography;

namespace Cotejo.Application.Tenancy;

/// <summary>
/// The client id of an API credential (ADR-0011 A2): <c>cotejo-int-</c> plus 26 lower-case base32 characters from a
/// cryptographic random source (130 bits). It is generated before the identity provider is called, so a create
/// with an unknown outcome can be checked by looking the id up.
/// </summary>
public static class CredentialClientId
{
    /// <summary>The prefix of every credential client id.</summary>
    public const string Prefix = "cotejo-int-";

    /// <summary>Number of random characters after the prefix.</summary>
    public const int RandomLength = 26;

    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";

    /// <summary>Generates a new random client id.</summary>
    public static string Generate()
    {
        Span<char> suffix = stackalloc char[RandomLength];
        for (var index = 0; index < suffix.Length; index++)
        {
            suffix[index] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return string.Concat(Prefix, suffix);
    }

    /// <summary>Whether <paramref name="clientId"/> has the prefix and 26 base32 characters.</summary>
    public static bool IsValid(string? clientId) =>
        clientId is not null
        && clientId.Length == Prefix.Length + RandomLength
        && clientId.StartsWith(Prefix, StringComparison.Ordinal)
        && clientId.AsSpan(Prefix.Length).IndexOfAnyExcept(Alphabet) < 0;
}
