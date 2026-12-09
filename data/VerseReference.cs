namespace navigationshurely.data;

/// <summary>
/// Lightweight, serialisable location for a bookmark. It intentionally stores
/// coordinates only, so settings do not retain or persist verse text or UI state.
/// </summary>
public sealed class VerseReference
{
    public int BookId { get; init; }
    public int Chapter { get; init; }
    public int VerseNumber { get; init; }
}
