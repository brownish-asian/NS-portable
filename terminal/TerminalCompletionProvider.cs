using System.Collections.Generic;

namespace navigationshurely.terminal;

/// <summary>Scaffold for tab completion; virtual filesystem completion is not wired yet.</summary>
public sealed class TerminalCompletionProvider
{
    public IReadOnlyList<string> GetCompletions(string input) =>
        System.Array.Empty<string>();
}
