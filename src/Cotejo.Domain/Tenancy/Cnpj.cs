using System.Text;
using Cotejo.Domain.Results;

namespace Cotejo.Domain.Tenancy;

/// <summary>
/// A CNPJ (ADR-0014 section 4): 14 upper-case characters, the first 12 digits or letters <c>A-Z</c>
/// (alphanumeric CNPJ, Receita Federal IN 2.229/2024) and the last 2 numeric check digits. The check digits use
/// the official modulo-11 weights over each character's value, its ASCII code minus 48.
/// </summary>
/// <remarks>
/// A CNPJ is Personal data (ADR-0010): it is never put in an error message, an exception or <see cref="ToString"/>.
/// </remarks>
public sealed record Cnpj
{
    /// <summary>Error code of an invalid CNPJ.</summary>
    public const string InvalidCode = "tenancy.cnpj_invalid";

    /// <summary>Length of a normalized CNPJ.</summary>
    public const int Length = 14;

    private static readonly int[] FirstWeights = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
    private static readonly int[] SecondWeights = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];

    private Cnpj(string value) => Value = value;

    /// <summary>The normalized value: 14 upper-case characters, no mask.</summary>
    public string Value { get; }

    /// <summary>
    /// Trims the input, drops the mask (<c>.</c>, <c>/</c>, <c>-</c>), upper-cases it and validates it.
    /// Returns a <see cref="ErrorKind.Validation"/> error when it is not a valid CNPJ.
    /// </summary>
    public static Result<Cnpj> Create(string? input)
    {
        var normalized = Normalize(input);
        return normalized is not null && IsValid(normalized)
            ? new Cnpj(normalized)
            : Error.Validation(InvalidCode, "The CNPJ is not valid.");
    }

    /// <summary>Never prints the value.</summary>
    public override string ToString() => nameof(Cnpj);

    private static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var builder = new StringBuilder(Length);
        foreach (var c in input.Trim())
        {
            if (c is '.' or '/' or '-')
            {
                continue;
            }

            builder.Append(char.ToUpperInvariant(c));
        }

        return builder.ToString();
    }

    private static bool IsValid(string value)
    {
        if (value.Length != Length)
        {
            return false;
        }

        for (var i = 0; i < Length; i++)
        {
            var c = value[i];
            var isDigit = c is >= '0' and <= '9';
            var isLetter = c is >= 'A' and <= 'Z';
            if (i < 12 ? !(isDigit || isLetter) : !isDigit)
            {
                return false;
            }
        }

        if (value.All(c => c == value[0]))
        {
            return false;
        }

        var first = CheckDigit(value.AsSpan(0, 12), FirstWeights);
        var second = CheckDigit(value.AsSpan(0, 13), SecondWeights);

        return value[12] - '0' == first && value[13] - '0' == second;
    }

    private static int CheckDigit(ReadOnlySpan<char> characters, int[] weights)
    {
        var sum = 0;
        for (var i = 0; i < characters.Length; i++)
        {
            sum += (characters[i] - '0') * weights[i];
        }

        var remainder = sum % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }

    private bool PrintMembers(StringBuilder builder) => false;
}
