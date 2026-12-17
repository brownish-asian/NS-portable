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
        "stat", "sudo", "tail", "touch", "tree", "useprofile", "vim", "design", "wc", "whoami", "passwd"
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

        string[] words = before.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string previous = words.LastOrDefault() ?? string.Empty;
        if (previous.Equals("useprofile", StringComparison.OrdinalIgnoreCase))
            return _librarian.CompleteProfiles(partial);

        if (previous.Equals("vim", StringComparison.OrdinalIgnoreCase) ||
            previous.Equals("import", StringComparison.OrdinalIgnoreCase) ||
            previous.Equals("background-import", StringComparison.OrdinalIgnoreCase))
            return _librarian.CompletePaths(partial);

        if (words.Length >= 1 && words[0].Equals("design", StringComparison.OrdinalIgnoreCase))
        {
            if (words.Length == 1)
                return Match(partial, "image", "set");

            if (words.Length == 2 && words[1].Equals("image", StringComparison.OrdinalIgnoreCase))
                return Match(partial, "list", "import", "pick", "paste", "cycle", "background", "remove", "background-import", "background-pick");

            if (words.Length == 2 && words[1].Equals("set", StringComparison.OrdinalIgnoreCase))
                return CompleteImageNames(partial);

            if (words.Length == 3 && words[1].Equals("image", StringComparison.OrdinalIgnoreCase) &&
                (words[2].Equals("remove", StringComparison.OrdinalIgnoreCase) ||
                 words[2].Equals("background", StringComparison.OrdinalIgnoreCase) ||
                 words[2].Equals("cycle", StringComparison.OrdinalIgnoreCase)))
                return CompleteImageNames(partial);

            if (words.Length == 3 && words[1].Equals("set", StringComparison.OrdinalIgnoreCase))
                return Match(partial, "x", "y", "left", "top", "width", "height", "zindex", "opacity", "cycle");

            if (words.Length == 4 && words[1].Equals("set", StringComparison.OrdinalIgnoreCase) &&
                words[3].Equals("cycle", StringComparison.OrdinalIgnoreCase))
                return Match(partial, "on", "off");

            if (words.Length == 4 && words[1].Equals("image", StringComparison.OrdinalIgnoreCase) &&
                words[2].Equals("cycle", StringComparison.OrdinalIgnoreCase))
                return Match(partial, "on", "off");
        }

        return _librarian.CompletePaths(partial);
    }

    private string[] CompleteImageNames(string partial) => _librarian.CurrentProfile.ImageDesigns
        .Select(image => image.Name)
        .Where(name => name.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
        .ToArray();

    private static string[] Match(string partial, params string[] values) => values
        .Where(value => value.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
        .ToArray();
}
