using System.Collections.Generic;

namespace navigationshurely.terminal;

/// <summary>Tokenised terminal command; parsing is owned by the terminal layer.</summary>
public sealed record TerminalCommand(string Name, IReadOnlyList<string> Arguments);
