namespace Cotejo.Domain.UnitTests.Abstractions;

/// <summary>
/// Reads the RFC 9562 fields of a UUID from its big-endian (network order) bytes, independently of
/// the production code under test.
/// </summary>
internal static class Uuid
{
    /// <summary>Version: the high nibble of octet 6.</summary>
    public static int VersionOf(Guid id) => Bytes(id)[6] >> 4;

    /// <summary>Variant: the two high bits of octet 8 (<c>0b10</c> for RFC 9562).</summary>
    public static int VariantBitsOf(Guid id) => Bytes(id)[8] >> 6;

    /// <summary>UUID v7 <c>unix_ts_ms</c>: octets 0-5, big-endian milliseconds since the Unix epoch.</summary>
    public static DateTimeOffset TimestampOf(Guid id)
    {
        var bytes = Bytes(id);
        long milliseconds = 0;
        for (var i = 0; i < 6; i++)
        {
            milliseconds = (milliseconds << 8) | bytes[i];
        }

        return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
    }

    private static byte[] Bytes(Guid id) => id.ToByteArray(bigEndian: true);
}
