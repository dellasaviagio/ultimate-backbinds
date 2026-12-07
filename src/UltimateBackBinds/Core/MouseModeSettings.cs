using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UltimateBackBinds.Core;

/// <summary>Stick that moves the pointer in mouse mode; the other one scrolls. Stored by name.</summary>
public enum MouseStick { Left, Right }

/// <summary>
/// "Modo mouse" of one profile (spec §2 "Modo mouse", configuration schema <c>MouseMode</c>). Missing
/// or null in the file → off with the defaults; speeds are clamped to 1–10 and an unknown stick name
/// becomes <see cref="MouseStick.Left"/> (<see cref="Normalize"/>). Reading never fails the
/// configuration (<see cref="MouseModeSettingsJsonConverter"/>). Pure: no Win32, no WPF.
/// </summary>
[JsonConverter(typeof(MouseModeSettingsJsonConverter))]
public sealed class MouseModeSettings
{
    public const int MinSpeed = 1;
    public const int MaxSpeed = 10;
    public const int DefaultSpeed = 5;

    /// <summary>"Usar os analógicos como mouse neste perfil".</summary>
    public bool Enabled { get; set; }

    /// <summary>"Analógico do ponteiro".</summary>
    public MouseStick PointerStick { get; set; } = MouseStick.Left;

    /// <summary>"Velocidade do ponteiro", 1–10.</summary>
    public int PointerSpeed { get; set; } = DefaultSpeed;

    /// <summary>"Velocidade da rolagem", 1–10.</summary>
    public int ScrollSpeed { get; set; } = DefaultSpeed;

    /// <summary>The stick that scrolls: always the other one.</summary>
    [JsonIgnore]
    public MouseStick ScrollStick => PointerStick == MouseStick.Right ? MouseStick.Left : MouseStick.Right;

    public MouseModeSettings Clone() => new()
    {
        Enabled = Enabled,
        PointerStick = PointerStick,
        PointerSpeed = PointerSpeed,
        ScrollSpeed = ScrollSpeed,
    };

    /// <summary>The copy a duplicated profile gets ("Duplicar"): equal values, independent object;
    /// defaults when there is nothing to copy.</summary>
    public static MouseModeSettings CopyOf(MouseModeSettings? source) => Normalize(source?.Clone());

    /// <summary>Repairs loaded settings in place (null → new defaults) and returns them.</summary>
    public static MouseModeSettings Normalize(MouseModeSettings? settings)
    {
        if (settings == null) return new MouseModeSettings();
        settings.PointerSpeed = ClampSpeed(settings.PointerSpeed);
        settings.ScrollSpeed = ClampSpeed(settings.ScrollSpeed);
        if (!Enum.IsDefined(settings.PointerStick)) settings.PointerStick = MouseStick.Left;
        return settings;
    }

    public static int ClampSpeed(int level) => Math.Clamp(level, MinSpeed, MaxSpeed);
}

/// <summary>
/// Reads <see cref="MouseModeSettings"/> leniently, so a hand-edited or damaged value never makes the
/// whole configuration invalid: a value that is not an object → defaults; <c>Enabled</c> true/false
/// (or the strings "true"/"false", any case), anything else → false; speeds any JSON number or numeric
/// string, rounded and clamped to 1–10, anything else → 5; <c>PointerStick</c> a known name (any case)
/// or a defined number, anything else → Left. Member names match ignoring case; unknown members are
/// skipped. Writes the four members as usual (the stick by name).
/// </summary>
public sealed class MouseModeSettingsJsonConverter : JsonConverter<MouseModeSettings>
{
    public override MouseModeSettings Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var settings = new MouseModeSettings();
        using var document = JsonDocument.ParseValue(ref reader); // consumes the whole value, whatever it is
        if (document.RootElement.ValueKind != JsonValueKind.Object) return settings;
        foreach (var member in document.RootElement.EnumerateObject())
        {
            if (Is(member, nameof(MouseModeSettings.Enabled))) settings.Enabled = ReadBool(member.Value);
            else if (Is(member, nameof(MouseModeSettings.PointerStick))) settings.PointerStick = ReadStick(member.Value);
            else if (Is(member, nameof(MouseModeSettings.PointerSpeed))) settings.PointerSpeed = ReadSpeed(member.Value);
            else if (Is(member, nameof(MouseModeSettings.ScrollSpeed))) settings.ScrollSpeed = ReadSpeed(member.Value);
        }
        return settings;
    }

    public override void Write(Utf8JsonWriter writer, MouseModeSettings value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteBoolean(nameof(MouseModeSettings.Enabled), value.Enabled);
        writer.WriteString(nameof(MouseModeSettings.PointerStick),
            Enum.IsDefined(value.PointerStick) ? value.PointerStick.ToString() : nameof(MouseStick.Left));
        writer.WriteNumber(nameof(MouseModeSettings.PointerSpeed), MouseModeSettings.ClampSpeed(value.PointerSpeed));
        writer.WriteNumber(nameof(MouseModeSettings.ScrollSpeed), MouseModeSettings.ClampSpeed(value.ScrollSpeed));
        writer.WriteEndObject();
    }

    private static bool Is(JsonProperty member, string name) => string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase);

    private static bool ReadBool(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.String => string.Equals(value.GetString()?.Trim(), "true", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    private static int ReadSpeed(JsonElement value)
    {
        double number;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetDouble(out number)) return MouseModeSettings.DefaultSpeed;
        }
        else if (value.ValueKind != JsonValueKind.String ||
                 !double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        {
            return MouseModeSettings.DefaultSpeed;
        }
        if (double.IsNaN(number)) return MouseModeSettings.DefaultSpeed;
        double clamped = Math.Clamp(Math.Round(number, MidpointRounding.AwayFromZero), MouseModeSettings.MinSpeed, MouseModeSettings.MaxSpeed);
        return (int)clamped;
    }

    private static MouseStick ReadStick(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var name = value.GetString()?.Trim();
                return !string.IsNullOrEmpty(name) && !int.TryParse(name, out _) &&
                       Enum.TryParse(name, ignoreCase: true, out MouseStick parsed) && Enum.IsDefined(parsed)
                    ? parsed
                    : MouseStick.Left;
            case JsonValueKind.Number:
                return value.TryGetInt32(out int number) && Enum.IsDefined((MouseStick)number) ? (MouseStick)number : MouseStick.Left;
            default:
                return MouseStick.Left;
        }
    }
}
