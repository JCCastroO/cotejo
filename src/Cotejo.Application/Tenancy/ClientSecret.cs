namespace Cotejo.Application.Tenancy;

/// <summary>
/// The secret of an API credential (ADR-0013 section 2). It is shown to the tenant once and never logged,
/// traced or stored, so <see cref="ToString"/> returns a fixed mask: a log call, string interpolation or the
/// <c>ToString</c> of a record that holds it cannot leak the value. Only <see cref="Reveal"/> returns it.
/// </summary>
public sealed class ClientSecret
{
    /// <summary>The text <see cref="ToString"/> returns for every secret.</summary>
    public const string Mask = "********";

    private readonly string _value;

    /// <summary>Wraps <paramref name="value"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="value"/> is null or empty.</exception>
    public ClientSecret(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        _value = value;
    }

    /// <summary>The secret itself. Call it only where it is returned to the tenant.</summary>
    public string Reveal() => _value;

    /// <inheritdoc />
    public override string ToString() => Mask;
}
