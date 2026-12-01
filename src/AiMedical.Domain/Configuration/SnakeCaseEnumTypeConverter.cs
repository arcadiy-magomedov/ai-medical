using System.Collections.Frozen;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;

namespace AiMedical.Domain.Configuration;

/// <summary>
/// Converts <c>snake_case</c> (via <see cref="JsonStringEnumMemberNameAttribute"/>) and standard enum member strings to and from <typeparamref name="TEnum"/> for configuration binding.
/// </summary>
/// <typeparam name="TEnum">The target enumeration type.</typeparam>
public sealed class SnakeCaseEnumTypeConverter<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] TEnum> : TypeConverter
    where TEnum : struct, Enum
{
    private static readonly FrozenDictionary<string, TEnum> _nameToValueMap = BuildNameToValueMap();
    private static readonly FrozenDictionary<TEnum, string> _valueToWireNameMap = BuildValueToWireNameMap();

    /// <inheritdoc />
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) =>
        sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

    /// <inheritdoc />
    public override bool CanConvertTo(ITypeDescriptorContext? context, [NotNullWhen(true)] Type? destinationType) =>
        destinationType == typeof(string) || base.CanConvertTo(context, destinationType);

    /// <inheritdoc />
    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
    {
        if (value is string text)
        {
            string trimmed = text.Trim();
            if (_nameToValueMap.TryGetValue(trimmed, out TEnum mapped))
            {
                return mapped;
            }

            throw new FormatException($"Value '{text}' is not a valid {typeof(TEnum).Name} token.");
        }

        return base.ConvertFrom(context, culture, value);
    }

    /// <inheritdoc />
    public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType)
    {
        if (destinationType == typeof(string) && value is TEnum enumValue && _valueToWireNameMap.TryGetValue(enumValue, out string? wireName))
        {
            return wireName;
        }

        return base.ConvertTo(context, culture, value, destinationType);
    }

    private static FrozenDictionary<string, TEnum> BuildNameToValueMap()
    {
        var map = new Dictionary<string, TEnum>(StringComparer.OrdinalIgnoreCase);
        foreach (FieldInfo field in typeof(TEnum).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var enumValue = (TEnum)field.GetValue(null)!;
            map[field.Name] = enumValue;

            JsonStringEnumMemberNameAttribute? wireAttr = field.GetCustomAttribute<JsonStringEnumMemberNameAttribute>();
            if (wireAttr is not null && !string.IsNullOrWhiteSpace(wireAttr.Name))
            {
                map[wireAttr.Name] = enumValue;
            }
        }

        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<TEnum, string> BuildValueToWireNameMap()
    {
        var map = new Dictionary<TEnum, string>();
        foreach (FieldInfo field in typeof(TEnum).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var enumValue = (TEnum)field.GetValue(null)!;
            JsonStringEnumMemberNameAttribute? wireAttr = field.GetCustomAttribute<JsonStringEnumMemberNameAttribute>();
            map[enumValue] = wireAttr is not null && !string.IsNullOrWhiteSpace(wireAttr.Name)
                ? wireAttr.Name
                : field.Name;
        }

        return map.ToFrozenDictionary();
    }
}
