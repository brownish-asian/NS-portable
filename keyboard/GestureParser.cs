using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;

namespace navigationshurely.keyboard;

/// <summary>Parses and formats human-readable physical-key gesture specifications.</summary>
public static class GestureParser
{
    private static readonly Dictionary<string, Key> KeyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Backspace"] = Key.Back,
        ["Return"] = Key.Enter,
        ["Esc"] = Key.Escape,
        ["PgUp"] = Key.PageUp,
        ["PgDn"] = Key.PageDown,
        ["Del"] = Key.Delete,
        ["Ins"] = Key.Insert,
        ["LeftArrow"] = Key.Left,
        ["RightArrow"] = Key.Right,
        ["UpArrow"] = Key.Up,
        ["DownArrow"] = Key.Down,
        [","] = Key.OemComma,
        ["."] = Key.OemPeriod
    };

    private static readonly Dictionary<Key, string> KeyNames = new()
    {
        [Key.Back] = "Backspace",
        [Key.Enter] = "Enter",
        [Key.Escape] = "Escape",
        [Key.PageUp] = "PageUp",
        [Key.PageDown] = "PageDown",
        [Key.Delete] = "Delete",
        [Key.Insert] = "Insert",
        [Key.OemComma] = ",",
        [Key.OemPeriod] = "."
    };

    public static bool TryParse(string? specification, out Gesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(specification))
            return false;

        string[] parts = specification.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts.Any(string.IsNullOrWhiteSpace))
            return false;

        KeyModifiers modifiers = KeyModifiers.None;
        bool hasKey = false;
        Key key = Key.None;

        foreach (string part in parts)
        {
            if (TryParseModifier(part, out KeyModifiers modifier))
            {
                if (modifiers.HasFlag(modifier))
                    return false;

                modifiers |= modifier;
                continue;
            }

            if (hasKey)
                return false;

            if (!TryParseKey(part, out key))
                return false;

            hasKey = true;
        }

        if (!hasKey || !Gesture.TryCreate(key, modifiers, out gesture))
            return false;

        return true;
    }

    public static Gesture Parse(string specification)
    {
        if (!TryParse(specification, out Gesture gesture))
            throw new FormatException($"Invalid keyboard gesture: '{specification}'.");

        return gesture;
    }

    public static string Format(Gesture gesture)
    {
        var parts = new List<string>(5);

        if (gesture.Modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (gesture.Modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (gesture.Modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (gesture.Modifiers.HasFlag(KeyModifiers.Meta)) parts.Add("Meta");

        parts.Add(KeyNames.TryGetValue(gesture.Key, out string? name)
            ? name
            : FormatKeyName(gesture.Key));

        return string.Join("+", parts);
    }

    /// <summary>
    /// Formats a gesture for visible shortcut labels. This is presentation
    /// only; resolving and parsing continue to use physical Key values.
    /// </summary>
    public static string FormatForDisplay(Gesture gesture)
    {
        var parts = new List<string>(5);
        bool shift = gesture.Modifiers.HasFlag(KeyModifiers.Shift);

        if (gesture.Modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (gesture.Modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (gesture.Modifiers.HasFlag(KeyModifiers.Meta)) parts.Add("Meta");

        string keyName = gesture.Key switch
        {
            Key.OemQuestion => shift ? "?" : "/",
            Key.OemSemicolon => shift ? ":" : ";",
            Key.OemComma => shift ? "<" : ",",
            Key.OemPeriod => shift ? ">" : ".",
            Key.OemQuotes => shift ? "\"" : "'",
            Key.OemOpenBrackets => shift ? "{" : "[",
            Key.OemCloseBrackets => shift ? "}" : "]",
            Key.OemPlus => shift ? "+" : "=",
            Key.OemMinus => shift ? "_" : "-",
            Key.OemBackslash => shift ? "|" : "\\",
            _ => KeyNames.TryGetValue(gesture.Key, out string? name)
                ? name
                : FormatKeyName(gesture.Key)
        };

        // Unshifted letter keys are shown in their normal text form, matching
        // the legacy navigation hints and quantifier aliases.
        string enumKeyName = gesture.Key.ToString();
        if (enumKeyName.Length == 1 && char.IsLetter(enumKeyName[0]))
            keyName = shift ? enumKeyName.ToUpperInvariant() : enumKeyName.ToLowerInvariant();

        // The shifted punctuation glyph already communicates the Shift key.
        // For all other keys, preserve the explicit modifier in the label.
        if (shift && gesture.Key is not (
                Key.OemQuestion or Key.OemSemicolon or Key.OemComma or
                Key.OemPeriod or Key.OemQuotes or Key.OemOpenBrackets or
                Key.OemCloseBrackets or Key.OemPlus or Key.OemMinus or
                Key.OemBackslash))
        {
            parts.Insert(gesture.Modifiers.HasFlag(KeyModifiers.Control) ? 1 : 0, "Shift");
        }

        parts.Add(keyName);
        return string.Join("+", parts);
    }

    private static bool TryParseModifier(string token, out KeyModifiers modifier)
    {
        modifier = token.ToUpperInvariant() switch
        {
            "CTRL" or "CONTROL" => KeyModifiers.Control,
            "SHIFT" => KeyModifiers.Shift,
            "ALT" => KeyModifiers.Alt,
            "META" or "CMD" or "COMMAND" or "WIN" => KeyModifiers.Meta,
            _ => KeyModifiers.None
        };

        return modifier != KeyModifiers.None;
    }

    private static bool TryParseKey(string token, out Key key)
    {
        if (KeyAliases.TryGetValue(token, out key))
            return true;

        // Accept ordinary number-row notation ("1") as well as Avalonia's
        // enum spelling ("D1"). Numpad keys remain explicitly named.
        if (token.Length == 1 && token[0] >= '0' && token[0] <= '9')
        {
            key = (Key)((int)Key.D0 + token[0] - '0');
            return Gesture.IsUsableKey(key);
        }

        return Enum.TryParse(token, ignoreCase: true, out key) && Gesture.IsUsableKey(key);
    }

    private static string FormatKeyName(Key key)
    {
        string name = key.ToString();
        if (name.Length == 2 && name[0] == 'D' && name[1] >= '0' && name[1] <= '9')
            return name[1].ToString();

        return name;
    }
}
