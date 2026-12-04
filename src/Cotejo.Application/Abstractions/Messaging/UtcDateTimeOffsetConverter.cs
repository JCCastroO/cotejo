using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// Writes and reads every <see cref="DateTimeOffset"/> of an integration event in UTC, so payloads
/// always carry offset <c>+00:00</c> and deserialized values have <see cref="TimeSpan.Zero"/> offset.
/// </summary>
internal sealed class UtcDateTimeOffsetConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetDateTimeOffset().ToUniversalTime();

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToUniversalTime());
}
