using navigationshurely.keyboard;

namespace navigationshurely.list;

/// <summary>
/// A semantic movement action and the shortcut currently resolving to it.
/// </summary>
public sealed class MovementEnderEntry
{
    public ActionId ActionId { get; init; }
    public string Shortcut { get; init; } = string.Empty;
    public string Meaning { get; init; } = string.Empty;
}
