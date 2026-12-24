using System;
using Avalonia.Input;

namespace navigationshurely.keyboard;

/// <summary>
/// A physical Avalonia key and its modifier state. This deliberately represents
/// a key gesture rather than the character produced by the current keyboard layout.
/// </summary>
public readonly record struct Gesture
{
    private const KeyModifiers SupportedModifiers =
        KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta;

    public Key Key { get; }
    public KeyModifiers Modifiers { get; }

    public Gesture(Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        if (!IsUsableKey(key))
            throw new ArgumentOutOfRangeException(nameof(key), key, "A gesture must contain one physical, non-modifier key.");

        if ((modifiers & ~SupportedModifiers) != 0)
            throw new ArgumentOutOfRangeException(nameof(modifiers), modifiers, "The gesture contains unsupported modifier flags.");

        Key = key;
        Modifiers = modifiers;
    }

    private Gesture(Key key, KeyModifiers modifiers, bool validated)
    {
        // Used only after TryCreate has checked the key and modifier mask.
        Key = key;
        Modifiers = modifiers;
    }

    public bool HasModifier(KeyModifiers modifier) => Modifiers.HasFlag(modifier);

    public static bool TryCreate(Key key, KeyModifiers modifiers, out Gesture gesture)
    {
        if (!IsUsableKey(key) || (modifiers & ~SupportedModifiers) != 0)
        {
            gesture = default;
            return false;
        }

        gesture = new Gesture(key, modifiers, validated: true);
        return true;
    }

    internal static bool IsUsableKey(Key key)
    {
        if (!Enum.IsDefined(key) || key == Key.None)
            return false;

        return key is not (
            Key.LeftShift or Key.RightShift or
            Key.LeftCtrl or Key.RightCtrl or
            Key.LeftAlt or Key.RightAlt);
    }

    public override string ToString() => GestureParser.Format(this);
}
