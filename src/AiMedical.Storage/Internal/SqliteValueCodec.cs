using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using AiMedical.Domain.Configuration;
using AiMedical.Domain.Primitives;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Internal;

internal static class SqliteValueCodec
{
    private const string IsoUtcFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private const string DateOnlyIsoFormat = "yyyy-MM-dd";

    public static string FormatUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString(IsoUtcFormat, CultureInfo.InvariantCulture);

    public static object FormatNullableUtc(DateTimeOffset? timestamp) =>
        timestamp.HasValue ? FormatUtc(timestamp.Value) : DBNull.Value;

    public static DateTimeOffset ParseUtc(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    public static DateTimeOffset? ReadNullableUtc(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : ParseUtc(reader.GetString(ordinal));

    public static string FormatDateOnly(DateOnly date) =>
        date.ToString(DateOnlyIsoFormat, CultureInfo.InvariantCulture);

    public static object FormatNullableDateOnly(DateOnly? date) =>
        date.HasValue ? FormatDateOnly(date.Value) : DBNull.Value;

    public static DateOnly ParseDateOnly(string value) =>
        DateOnly.ParseExact(value, DateOnlyIsoFormat, CultureInfo.InvariantCulture);

    public static DateOnly? ReadNullableDateOnly(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : ParseDateOnly(reader.GetString(ordinal));

    public static Guid ReadGuid(SqliteDataReader reader, int ordinal) =>
        Guid.ParseExact(reader.GetString(ordinal), "D");

    public static Guid? ReadNullableGuid(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Guid.ParseExact(reader.GetString(ordinal), "D");

    public static object FormatNullableGuid(Guid? id) =>
        id.HasValue ? UuidV7.FormatCanonical(id.Value) : DBNull.Value;

    public static decimal ReadDecimalFromReal(SqliteDataReader reader, int ordinal)
    {
        double raw = reader.GetDouble(ordinal);
        return decimal.Parse(raw.ToString("G15", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    public static decimal? ReadNullableDecimalFromReal(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : ReadDecimalFromReal(reader, ordinal);

    public static object FormatNullableDecimalAsReal(decimal? value) =>
        value.HasValue ? Convert.ToDouble(value.Value, CultureInfo.InvariantCulture) : DBNull.Value;

    public static double FormatDecimalAsReal(decimal value) =>
        Convert.ToDouble(value, CultureInfo.InvariantCulture);

    public static int? ReadNullableInt32(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);

    public static long? ReadNullableInt64(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);

    public static string? ReadNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static object FormatNullableObject<T>(T? value)
        where T : struct =>
        value.HasValue ? value.Value : DBNull.Value;

    public static object FormatNullableString(string? value) =>
        value is not null ? value : DBNull.Value;

    public static string ToWireEnum<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        TypeConverter converter = TypeDescriptor.GetConverter(typeof(TEnum));
        return converter.ConvertToInvariantString(value)
            ?? throw new InvalidOperationException($"Failed to convert {typeof(TEnum).Name} value '{value}' to wire token.");
    }

    public static TEnum ParseWireEnum<TEnum>(string wireValue)
        where TEnum : struct, Enum
    {
        TypeConverter converter = new SnakeCaseEnumTypeConverter<TEnum>();
        object? converted = converter.ConvertFromInvariantString(wireValue);
        return converted is TEnum typed
            ? typed
            : throw new FormatException($"Invalid {typeof(TEnum).Name} token '{wireValue}'.");
    }

    public static TEnum? ReadNullableWireEnum<TEnum>(SqliteDataReader reader, int ordinal)
        where TEnum : struct, Enum =>
        reader.IsDBNull(ordinal) ? null : ParseWireEnum<TEnum>(reader.GetString(ordinal));

    public static string SerializeStringList(IReadOnlyList<string> items) =>
        JsonSerializer.Serialize(items);

    public static IReadOnlyList<string> DeserializeStringList(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        string[]? parsed = JsonSerializer.Deserialize<string[]>(json);
        return parsed ?? [];
    }

    public static void EnsureJsonObject(string json, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("JSON object payload must not be blank.", parameterName);
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Expected a valid JSON object payload.", parameterName);
        }
    }

    public static string NormalizeSha256HexLower(string sha256Hex, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(sha256Hex))
        {
            throw new ArgumentException("SHA-256 hex digest must not be blank.", parameterName);
        }

        string trimmed = sha256Hex.Trim();
        if (trimmed.Length != 64)
        {
            throw new ArgumentException("Expected a 64-character hexadecimal SHA-256 string.", parameterName);
        }

        char[] chars = new char[64];
        for (int i = 0; i < 64; i++)
        {
            char c = trimmed[i];
            if (!char.IsAsciiHexDigit(c))
            {
                throw new ArgumentException("Expected a 64-character hexadecimal SHA-256 string.", parameterName);
            }

            chars[i] = c is >= 'A' and <= 'F' ? (char)(c + 32) : c;
        }

        return new string(chars);
    }
}
