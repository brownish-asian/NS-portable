using System.Collections.Generic;

namespace navigationshurely.terminal;

/// <summary>Scaffold for command history and Up/Down draft navigation.</summary>
public sealed class TerminalHistory
{
    private readonly List<string> _entries = new();
    public IReadOnlyList<string> Entries => _entries;

    public void Add(string command)
    {
        if (!string.IsNullOrWhiteSpace(command))
            _entries.Add(command);
    }
}
