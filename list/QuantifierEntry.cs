using navigationshurely.keyboard;

namespace navigationshurely.list;

/// <summary>
/// A semantic navigation quantity suggestion with its currently effective
/// keyboard shortcut. The suggestion does not depend on a character alias.
/// </summary>
public sealed class QuantifierEntry
{
    public ActionId ActionId { get; init; }
    public string Shortcut { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public bool IsFastQuantifier { get; init; }
}
