using System.Collections.Generic;

namespace navigationshurely.data;

/// <summary>Only the user's changes to the embedded alias catalogue are persisted.</summary>
public sealed class AliasOverrides
{
    public Dictionary<string, int> CustomMappings { get; set; } = new(System.StringComparer.Ordinal);
    public List<string> RemovedDefaultAliases { get; set; } = new();
}
