using System.Collections.Generic;

namespace navigationshurely.terminal;

/// <summary>Command history for one terminal session.</summary>
public sealed class TerminalHistory
{
    private readonly List<string> _entries = new();
    public IReadOnlyList<string> Entries => _entries;
    public void Add(string command)
    {
        if (!string.IsNullOrWhiteSpace(command) && (_entries.Count == 0 || _entries[^1] != command))
            _entries.Add(command);
    }
}
