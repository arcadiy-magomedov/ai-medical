using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiMedical.Harness.Inference;

/// <summary>
/// Tolerant JSON enum converter factory reading both <c>snake_case</c> and <c>PascalCase</c>/<c>camelCase</c> enum tokens
/// (plus integer values) while serializing canonical <c>snake_case</c>.
/// </summary>
internal sealed class FlexibleSnakeCaseEnumConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        Type converterType = typeof(FlexibleSnakeCaseEnumConverter<>).MakeGenericType(typeToConvert);
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated dynamically by CreateConverter via Activator.CreateInstance.")]
    private sealed class FlexibleSnakeCaseEnumConverter<TEnum> : JsonConverter<TEnum>
        where TEnum : struct, Enum
    {
        private static readonly Dictionary<string, TEnum> _lookup = BuildLookup();

        public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
            {
                return (TEnum)Enum.ToObject(typeof(TEnum), num);
            }

            if (reader.TokenType == JsonTokenType.String)
            {
                string? raw = reader.GetString();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    string normalized = NormalizeKey(raw);
                    if (_lookup.TryGetValue(normalized, out TEnum matched))
                    {
                        return matched;
                    }

                    if (TryMatchPrefixOrAlias(normalized, out TEnum fuzzy))
                    {
                        return fuzzy;
                    }

                    if (TryResolveSafeDefaultForUnknown(out TEnum safeDefault))
                    {
                        return safeDefault;
                    }
                }
            }

            throw new JsonException($"Unable to convert JSON token to enum '{typeof(TEnum).Name}'.");
        }

        public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
            writer.WriteStringValue(JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString()));

        private static bool TryMatchPrefixOrAlias(string normalizedKey, out TEnum matched)
        {
            foreach (KeyValuePair<string, TEnum> kv in _lookup)
            {
                if (kv.Key.StartsWith(normalizedKey, StringComparison.Ordinal)
                    || normalizedKey.StartsWith(kv.Key, StringComparison.Ordinal)
                    || (normalizedKey.Length >= 5 && kv.Key.Contains(normalizedKey, StringComparison.Ordinal)))
                {
                    matched = kv.Value;
                    return true;
                }
            }

            matched = default;
            return false;
        }

        private static bool TryResolveSafeDefaultForUnknown(out TEnum fallback)
        {
            string typeName = typeof(TEnum).Name;

            // Fail-closed for safety gate verdicts: unknown VerdictDecision -> Block, unknown EntailmentOutcome -> Unsupported.
            if (string.Equals(typeName, "VerdictDecision", StringComparison.Ordinal))
            {
                fallback = _lookup.TryGetValue("BLOCK", out TEnum blockVal) ? blockVal : default;
                return true;
            }

            if (string.Equals(typeName, "EntailmentOutcome", StringComparison.Ordinal))
            {
                fallback = _lookup.TryGetValue("UNSUPPORTED", out TEnum unsupVal) ? unsupVal : default;
                return true;
            }

            // All other non-gate classification enums (ClinicalAdviceSection, ClinicalSpecialistKind, etc.) degrade safely to default.
            fallback = default;
            return true;
        }

        private static Dictionary<string, TEnum> BuildLookup()
        {
            Dictionary<string, TEnum> map = new(StringComparer.Ordinal);
            foreach (TEnum val in Enum.GetValues<TEnum>())
            {
                string name = val.ToString();
                map[NormalizeKey(name)] = val;
                string snake = JsonNamingPolicy.SnakeCaseLower.ConvertName(name);
                map[NormalizeKey(snake)] = val;
            }

            return map;
        }

        private static string NormalizeKey(string input) =>
            new(input.Where(static c => char.IsLetterOrDigit(c)).Select(char.ToUpperInvariant).ToArray());
    }
}
