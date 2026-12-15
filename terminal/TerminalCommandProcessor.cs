using System;

namespace navigationshurely.terminal;

/// <summary>
/// Executes parsed terminal commands. Only `exit` and `neofetch` are active
/// in this milestone; the wider WPF command catalogue is not imported.
/// </summary>
public sealed class TerminalCommandProcessor
{
    public TerminalCommandResult Execute(TerminalCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        return command.Name.ToLowerInvariant() switch
        {
            "exit" when command.Arguments.Count == 0 =>
                new TerminalCommandResult(ExitRequested: true),
            "exit" => new TerminalCommandResult("Usage: exit"),
            "neofetch" when command.Arguments.Count == 0 =>
                new TerminalCommandResult(TerminalMessageCatalog.NeofetchMessage),
            "neofetch" => new TerminalCommandResult("Usage: neofetch"),
            _ => new TerminalCommandResult($"{command.Name}: command not found")
        };
    }
}
