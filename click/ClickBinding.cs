using navigationshurely.profiling;

namespace navigationshurely.click;

/// <summary>Mouse button used by a profile-owned click binding.</summary>
public enum ClickMouseButton
{
    Left,
    Right
}

/// <summary>Actions that can be assigned to a built-in text surface.</summary>
public enum ClickActionKind
{
    CloseApplication,
    ToggleGlobalUi,
    ToggleHints,
    HideControl,
    SwitchTranslation,
    IncreaseFontSize,
    DecreaseFontSize,
    OpenTerminal,
    NextProfile,
    SwitchProfile
}

/// <summary>An immutable action assigned to one control and one mouse button.</summary>
public sealed record ClickBinding(
    UserInterface Control,
    ClickMouseButton Button,
    ClickActionKind Action,
    double? Amount = null,
    string? ProfileName = null);
