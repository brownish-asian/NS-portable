using System;
using System.Collections.Generic;
using System.Linq;
using navigationshurely.profiling;
using navigationshurely.keyboard;

namespace navigationshurely.admininput;

/// <summary>Provides shell-command, virtual-path and profile-name completions.</summary>
public sealed class TerminalCompletionProvider
{
    private static readonly string[] Commands =
    [
        "basename", "cat", "cd", "clear", "colour", "color", "cp", "dirname", "echo", "exit",
        "find", "freemove", "grep", "help", "head", "history", "ls", "man", "mkdir", "mkprofile",
        "mv", "neofetch", "profiles", "pstn", "pwd", "quit", "reset", "rm", "rmdir", "shift",
        "stat", "sudo", "tail", "touch", "tree", "useprofile", "vim", "design", "wc", "whoami", "passwd",
        "instant-search", "instantsearch", "isearch", "scroll", "animate", "alias", "key", "click", "fitting"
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

        if (words.Length >= 1 && words[0].Equals("key", StringComparison.OrdinalIgnoreCase))
        {
            if (words.Length == 1)
                return Match(partial, "list", "show", "bind", "set", "unbind", "reset", "conflicts", "reload", "validate");

            string operation = words[1].ToLowerInvariant();
            if (words.Length == 2)
            {
                if (operation == "list")
                    return Match(partial, "--all").Concat(Match(partial,
                        Enum.GetNames(typeof(Context)))).ToArray();
                if (operation is "show" or "bind" or "set" or "unbind")
                    return CompleteActionIds(partial);
                if (operation == "reset")
                    return Match(partial, "--all").Concat(CompleteActionIds(partial)).ToArray();
                return Array.Empty<string>();
            }

            if (words.Length == 3 && (operation is "show" or "bind" or "set" or "unbind" or "reset"))
            {
                if (operation is "show" or "unbind" or "reset")
                    return Array.Empty<string>();
                return Match(partial,
                    "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z",
                    "Enter", "Escape", "Space", "Tab", "Backspace", "Delete", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
                    "Ctrl+T", "Ctrl+Q", "Ctrl+R", "Ctrl+,", "Ctrl+.", "Ctrl+Backspace", "Shift+OemQuestion", "OemQuestion", "OemSemicolon", "OemQuotes", ".", ",");
            }

            return Array.Empty<string>();
        }

        if (words.Length >= 1 && words[0].Equals("click", StringComparison.OrdinalIgnoreCase))
        {
            string operation = words.Length >= 2 ? words[1].ToLowerInvariant() : string.Empty;
            if (words.Length == 1)
                return Match(partial, "list", "show", "set", "clear", "reset", "reload", "validate", "help");

            if (words.Length == 2 && (operation is "show" or "set" or "clear"))
                return Match(partial, "titlebox", "translationbox", "versebox", "aliasbox", "frequencybox", "hintbox");

            if (words.Length == 3 && (operation is "set" or "clear" or "show"))
                return Match(partial, "left", "right");

            if (words.Length == 4 && operation == "set")
                return Match(partial, "close", "toggle-ui", "toggle-hints", "hide", "switch-translation",
                    "font-increase", "font-decrease", "open-terminal", "next-profile", "switch-profile");

            if (words.Length == 5 && operation == "set" && words[4].Equals("switch-profile", StringComparison.OrdinalIgnoreCase))
                return CompleteClickProfileNames(partial);

            return Array.Empty<string>();
        }

        if (previous.Equals("vim", StringComparison.OrdinalIgnoreCase))
        {
            IEnumerable<string> paths = _librarian.CompletePaths(partial);
            if (Profile.KeyboardConfigurationFileName.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                paths = paths.Append(Profile.KeyboardConfigurationFileName);
            if (Profile.ClickConfigurationFileName.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                paths = paths.Append(Profile.ClickConfigurationFileName);
            return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        if (previous.Equals("import", StringComparison.OrdinalIgnoreCase) ||
            previous.Equals("background-import", StringComparison.OrdinalIgnoreCase))
            return _librarian.CompletePaths(partial);

        if (words.Length == 1 && words[0].Equals("alias", StringComparison.OrdinalIgnoreCase))
            return Match(partial, "this", "remove");

        if (words.Length == 1 && words[0].Equals("animate", StringComparison.OrdinalIgnoreCase))
            return Match(partial, "add", "list", "remove", "clear");

        if (words.Length == 2 && words[0].Equals("alias", StringComparison.OrdinalIgnoreCase) &&
            words[1].Equals("remove", StringComparison.OrdinalIgnoreCase))
            return Array.Empty<string>();

        if (words.Length == 2 && words[0].Equals("animate", StringComparison.OrdinalIgnoreCase) &&
            words[1].Equals("add", StringComparison.OrdinalIgnoreCase))
        {
            var targets = new[] { "all", "titlebox", "translationbox", "versebox", "frequencybox", "aliasbox", "hintbox", "modebox", "rightlist", "bottomlist", "guidedhud", "guidedsearchbox", "bufferbox" }
                .Concat(_librarian.CurrentProfile.Designs.Select(item => item.Name));
            return targets.Where(value => value.StartsWith(partial, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        if (words.Length == 2 && words[0].Equals("animate", StringComparison.OrdinalIgnoreCase) &&
            (words[1].Equals("remove", StringComparison.OrdinalIgnoreCase) ||
             words[1].Equals("clear", StringComparison.OrdinalIgnoreCase)))
        {
            var targets = new[] { "all", "titlebox", "translationbox", "versebox", "frequencybox", "aliasbox", "hintbox", "modebox", "rightlist", "bottomlist", "guidedhud", "guidedsearchbox", "bufferbox" }
                .Concat(_librarian.CurrentProfile.Designs.Select(item => item.Name));
            return targets.Where(value => value.StartsWith(partial, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        if (words.Length == 3 && words[0].Equals("animate", StringComparison.OrdinalIgnoreCase) &&
            words[1].Equals("add", StringComparison.OrdinalIgnoreCase))
            return Match(partial, "all", "b", "c", "v", "s", "query", "filter", "choice");

        if (words.Length == 3 && words[0].Equals("animate", StringComparison.OrdinalIgnoreCase) &&
            (words[1].Equals("remove", StringComparison.OrdinalIgnoreCase) ||
             words[1].Equals("clear", StringComparison.OrdinalIgnoreCase)))
            return Match(partial, "all", "b", "c", "v", "s", "query", "filter", "choice");

        if (words.Length == 4 && words[0].Equals("animate", StringComparison.OrdinalIgnoreCase) &&
            words[1].Equals("add", StringComparison.OrdinalIgnoreCase))
            return Match(partial, "fade", "pulse", "zoom", "slide-left", "slide-right", "bounce", "rotate");

        if (words.Length >= 1 &&
            (words[0].Equals("instant-search", StringComparison.OrdinalIgnoreCase) ||
             words[0].Equals("instantsearch", StringComparison.OrdinalIgnoreCase) ||
             words[0].Equals("isearch", StringComparison.OrdinalIgnoreCase)))
            return Match(partial, "on", "off", "toggle", "status");

        if (words.Length == 1 && words[0].Equals("fitting", StringComparison.OrdinalIgnoreCase))
            return Match(partial, "auto", "manual", "status");

        if (words.Length >= 1 &&
            (words[0].Equals("scroll", StringComparison.OrdinalIgnoreCase) ||
             words[0].Equals("scrollwheel", StringComparison.OrdinalIgnoreCase) ||
             words[0].Equals("scroll-wheel", StringComparison.OrdinalIgnoreCase) ||
             words[0].Equals("wheel", StringComparison.OrdinalIgnoreCase)))
        {
            if (words.Length == 1)
                return Match(partial, "on", "off", "toggle", "status", "speed");
            if (words.Length == 2 && words[1].Equals("speed", StringComparison.OrdinalIgnoreCase))
                return Array.Empty<string>();
            return Array.Empty<string>();
        }

        if (words.Length >= 1 && words[0].Equals("design", StringComparison.OrdinalIgnoreCase))
        {
            if (words.Length == 1)
                return Match(partial, "list", "add", "duplicate", "remove", "set", "image");

            string action = words[1].ToLowerInvariant();
            if (words.Length == 2)
            {
                if (action == "image")
                    return Match(partial, "list", "import", "pick", "paste", "cycle", "background", "remove", "background-import", "background-pick");
                if (action is "set" or "remove" or "duplicate") return CompleteDesignNames(partial);
            }

            if (words.Length == 3)
            {
                if (action == "add")
                    return Match(partial, "rectangle", "circle", "ellipse", "triangle", "diamond", "line", "text", "textblock", "border", "scrollview", "image", "button", "textbox", "checkbox", "radiobutton", "label", "listbox", "combobox", "groupbox", "progressbar", "slider", "panel");
                if (action == "set")
                    return Match(partial, "x", "y", "left", "top", "width", "height", "z", "zindex", "text", "foreground", "fg", "background", "fill", "border", "stroke", "borderthickness", "stroke-width", "corner", "cornerradius", "fontsize", "opacity", "shadowcolor", "shadowblur", "shadowdepth", "value", "cycle");
                string imageAction = words[2].ToLowerInvariant();
                if (action == "image" && imageAction is "remove" or "background" or "cycle")
                    return CompleteImageNames(partial);
                if (action == "image" && imageAction is "import" or "pick" or "paste")
                    return Array.Empty<string>();
            }

            if (words.Length == 4 && action == "set" && words[3].Equals("cycle", StringComparison.OrdinalIgnoreCase))
                return Match(partial, "on", "off");
            if (words.Length == 4 && action == "image" && words[2].Equals("cycle", StringComparison.OrdinalIgnoreCase))
                return Match(partial, "on", "off");
        }

        return _librarian.CompletePaths(partial);
    }

    private IReadOnlyList<string> CompleteClickProfileNames(string partial)
    {
        // Profile names may contain spaces. The shell replaces the entire
        // current token, so emit a complete quoted token when needed; also
        // support a user who has already started typing an opening quote.
        char openingQuote = partial.Length > 0 && (partial[0] == '\"' || partial[0] == '\'')
            ? partial[0]
            : '\0';
        string prefix = openingQuote == '\0' ? partial : partial[1..];

        return _librarian.CompleteProfiles(prefix)
            .Select(name => openingQuote != '\0' || NeedsShellQuotes(name)
                ? "\"" + name.Replace("\\", "\\\\", StringComparison.Ordinal)
                    .Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
                : name)
            .ToArray();
    }

    private static bool NeedsShellQuotes(string value) => value.Any(character =>
        char.IsWhiteSpace(character) || character is '"' or '\\' or '\'' or ';' or '>');

    private static string[] CompleteActionIds(string partial) => ActionCatalog.Default.Definitions
        .Select(definition => definition.Id.Value)
        .Where(value => value.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToArray();

    private string[] CompleteDesignNames(string partial) => _librarian.CurrentProfile.Designs
        .Select(design => design.Name)
        .Where(name => name.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
        .ToArray();

    private string[] CompleteImageNames(string partial) => _librarian.CurrentProfile.ImageDesigns
        .Select(image => image.Name)
        .Where(name => name.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
        .ToArray();

    private static string[] Match(string partial, params string[] values) => values
        .Where(value => value.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
        .ToArray();
}
