using System;
using System.Collections.Generic;
using System.Linq;
using navigationshurely.profiling;

namespace navigationshurely.admininput;

/// <summary>Provides shell-command, virtual-path and profile-name completions.</summary>
public sealed class TerminalCompletionProvider
{
    private static readonly string[] Commands =
    [
        "basename", "cat", "cd", "clear", "colour", "color", "cp", "dirname", "echo", "exit",
        "find", "freemove", "grep", "help", "head", "history", "ls", "man", "mkdir", "mkprofile",
        "mv", "neofetch", "profiles", "pstn", "pwd", "quit", "reset", "rm", "rmdir", "shift",
        "stat", "sudo", "tail", "touch", "tree", "useprofile", "wc", "whoami", "passwd"
    ];

    private readonly Librarian _librarian;
    public TerminalCompletionProvider(Librarian librarian) => _librarian = librarian ?? throw new ArgumentNullException(nameof(librarian));

    public IReadOnlyList<string> GetCompletions(string input, int caret, out int replaceStart)
    {
        input ??= string.Empty;
        caret = Math.Clamp(caret, 0, input.Length);
        replaceStart = caret;
        while (replaceStart > 0 && !char.IsWhiteSpace(input[replaceStart - 1]) && input[replaceStart - 1] != ';' && input[replaceStart - 1] != '>')
            replaceStart--;
        string partial = input[replaceStart..caret];
        string before = input[..replaceStart].TrimEnd();

        if (before.Length == 0)
            return Commands.Where(x => x.StartsWith(partial, StringComparison.OrdinalIgnoreCase)).ToArray();

        string previous = before.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        if (previous.Equals("useprofile", StringComparison.OrdinalIgnoreCase))
            return _librarian.CompleteProfiles(partial);

        return _librarian.CompletePaths(partial);
    }
}
