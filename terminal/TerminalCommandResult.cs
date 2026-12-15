namespace navigationshurely.terminal;

/// <summary>Separates command output from terminal-control actions.</summary>
public sealed record TerminalCommandResult(string? Output = null, bool ExitRequested = false);
