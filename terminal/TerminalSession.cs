using System;
using System.Collections.ObjectModel;

namespace navigationshurely.terminal;

/// <summary>
/// Lifetime state for one open terminal window. This is intentionally
/// in-memory for now, matching the WPF behaviour (closing the terminal resets
/// its transcript and history; hiding/reopening can be added later).
/// </summary>
public sealed class TerminalSession
{
    public ObservableCollection<string> Transcript { get; } = new();

    public void AddCommand(string prompt, string command)
    {
        Transcript.Add($"{prompt}{command}");
    }

    public void AddResponse(string response)
    {
        if (!string.IsNullOrEmpty(response))
            Transcript.Add(response);
    }

    public void ClearTranscript() => Transcript.Clear();
}
