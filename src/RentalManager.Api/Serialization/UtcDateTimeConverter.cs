using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RentalManager.Api.Serialization;

/// <summary>
/// Reads every incoming date as an instant and writes it back as UTC.
/// A value without an offset is treated as UTC.
/// </summary>
public sealed class UtcDateTimeConverter : JsonConverter<DateTime>
{
    // "O" would always write seven fractional digits ("...:00.0000000Z"), so a whole
    // second would not come back as the string the client sent. "FFFFFFF" keeps the
    // full precision and drops the trailing zeros, decimal point included.
    private const string UtcFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'";

    public override DateTime Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Expected a date string but found {reader.TokenType}.");
        }

        var value = reader.GetString()!;

        // A JsonException keeps a malformed date a 400 instead of a 500.
        if (!DateTimeOffset.TryParse(
                value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            throw new JsonException($"'{value}' is not a valid date.");
        }

        return parsed.UtcDateTime;
    }

    public override void Write(
        Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };

        writer.WriteStringValue(utc.ToString(UtcFormat, CultureInfo.InvariantCulture));
    }
}
