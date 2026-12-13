namespace navigationshurely.list;

/// <summary>
/// A small presentation item for the characters that complete chapter/verse
/// movement commands. Kept separate from the input parser so the view can
/// display and optionally forward the same character the keyboard would send.
/// </summary>
public sealed class MovementEnderEntry
{
    public char Character { get; init; }
    public string Shortcut { get; init; } = string.Empty;
    public string Meaning { get; init; } = string.Empty;
}
