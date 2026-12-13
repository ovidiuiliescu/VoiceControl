using System.Globalization;
using System.Text.RegularExpressions;

namespace VoiceControl;

public enum VariableType { Key, Sequence, Number, Text, Boolean }

public sealed record ScriptBinding(string Name, VariableType Kind, string Default, Dictionary<string, string> Overrides)
{
    public static List<ScriptBinding> Defaults() =>
    [
        new("binding_quick_save_key", VariableType.Key, "F5", []),
        new("binding_quick_load_key", VariableType.Key, "F9", []),
        new("binding_open_save_menu", VariableType.Sequence, "Escape, 300ms, Down, Down, Enter, 300ms", []),
        new("binding_close_save_menu", VariableType.Sequence, "400ms, Escape, Escape", []),
        PauseKey()
    ];

    internal static ScriptBinding PauseKey() => new("binding_pause_key", VariableType.Key, "Escape",
        new() { ["Desktop"] = "Pause" });

    public string Value(string profile) => Overrides.GetValueOrDefault(profile, Default);

    public void Validate()
    {
        if (!Regex.IsMatch(Name, "^binding_[a-z][a-z0-9_]*$"))
            throw new FormatException("Start with binding_ and use lowercase letters, digits and underscores.");
        Parse(Default);
        foreach (var value in Overrides.Values) Parse(value);
    }

    public object Parse(string value)
    {
        switch (Kind)
        {
            case VariableType.Key:
                Keyboard.Validate(value);
                return value;
            case VariableType.Sequence:
                foreach (var _ in Sequence(value)) { }
                return value;
            case VariableType.Number:
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                    throw new FormatException("Use a number such as 350 or 1.5.");
                return number;
            case VariableType.Boolean:
                if (!bool.TryParse(value, out bool flag)) throw new FormatException("Use true or false.");
                return flag;
            default:
                return value;
        }
    }

    public static IEnumerable<Step> Sequence(string text)
    {
        foreach (var item in text.Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (item.EndsWith("ms", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(item.AsSpan(0, item.Length - 2).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var duration))
            {
                yield return new Wait(duration);
                continue;
            }
            var keys = item.Split('+', StringSplitOptions.TrimEntries);
            Keyboard.ValidateChord(keys);
            yield return new Keys(keys, 50);
        }
    }
}
