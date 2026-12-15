using System;
using System.Linq;

namespace navigationshurely.terminal;

/// <summary>
/// Converts one command line into a command name and arguments. Quoting,
/// escaping, pipes and command chaining are intentionally deferred.
/// </summary>
public sealed class TerminalCommandParser
{
    public TerminalCommand? Parse(string commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);

        string[] tokens = commandLine.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (tokens.Length == 0)
            return null;

        return new TerminalCommand(tokens[0], tokens.Skip(1).ToArray());
    }
}
