using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using navigationshurely.admininput;
using navigationshurely.layout;
using navigationshurely.profiling;

namespace navigationshurely.terminal;

/// <summary>Executes the supported terminal command set against the virtual filesystem.</summary>
public sealed class Processor
{
    private readonly Librarian _librarian;
    private readonly ShiftManager _shiftManager;
    private readonly Tokeniser _tokeniser = new();
    private readonly Func<string> _historyProvider;
    private bool _stopProcessing;
    private string _response = string.Empty;

    public event Action? ExitTerminal;
    public event Action? ClearTerminal;
    public event Action? FreeMoveRequested;
    public event Action<string>? AdminSecurityCommandRequested;
    public event Action<string, string>? VimRequested;
    public event Action<string, bool>? ImagePickRequested;
    public event Action<string>? ImagePasteRequested;
    public event Action<string>? SetBackgroundRequested;

    public Processor(Librarian librarian, Func<string>? historyProvider = null)
    {
        _librarian = librarian ?? throw new ArgumentNullException(nameof(librarian));
        _historyProvider = historyProvider ?? (() => string.Empty);
        _shiftManager = new ShiftManager(librarian);
    }

    public string Response()
    {
        string response = _response;
        _response = string.Empty;
        return response;
    }

    public TerminalCommandResult ProcessCommand(string commandLine)
    {
        _response = string.Empty;
        _stopProcessing = false;
        _exitWasRequested = false;
        if (!_tokeniser.TryTokenise(commandLine, out IReadOnlyList<Token> tokens, out string syntaxError))
            return new TerminalCommandResult(syntaxError);

        var statement = new List<Token>();
        var output = new List<string>();
        foreach (Token token in tokens)
        {
            if (token.Type == TokenType.Semicolon)
            {
                string response = ProcessStatement(statement);
                if (!string.IsNullOrEmpty(response)) output.Add(response);
                statement.Clear();
                if (_stopProcessing) break;
            }
            else statement.Add(token);
        }
        if (!_stopProcessing)
        {
            string response = ProcessStatement(statement);
            if (!string.IsNullOrEmpty(response)) output.Add(response);
        }
        _response = string.Join(Environment.NewLine, output);
        return new TerminalCommandResult(_response, _stopProcessing && _exitWasRequested);
    }

    private bool _exitWasRequested;

    private string ProcessStatement(List<Token> tokens)
    {
        if (tokens.Count == 0) return string.Empty;
        int redirect = tokens.FindIndex(x => x.Type is TokenType.OutputRedirect or TokenType.AppendRedirect);
        if (redirect >= 0)
        {
            if (redirect == 0 || redirect != tokens.Count - 2 || tokens[^1].Type is not (TokenType.Word or TokenType.String))
                return "Syntax error: redirection requires one destination filename.";
            bool append = tokens[redirect].Type == TokenType.AppendRedirect;
            string result = Execute(tokens.Take(redirect).ToList());
            if (_stopProcessing) return result;
            return _librarian.WriteFile(tokens[^1].Value, result, append);
        }
        if (tokens.Any(x => x.Type is TokenType.OutputRedirect or TokenType.AppendRedirect or TokenType.Semicolon))
            return "Invalid command syntax.";
        return Execute(tokens);
    }

    private string Execute(List<Token> tokens)
    {
        if (tokens.Count == 0) return string.Empty;
        if (tokens[0].Type != TokenType.Word || tokens.Any(x => x.Type is not (TokenType.Word or TokenType.String)))
            return "Invalid command syntax.";

        string command = tokens[0].Value.ToLowerInvariant();
        List<string> args = tokens.Skip(1).Select(x => x.Value).ToList();
        switch (command)
        {
            case "exit": case "quit":
                if (args.Count != 0) return "Usage: exit";
                _stopProcessing = true; _exitWasRequested = true; ExitTerminal?.Invoke(); return string.Empty;
            case "clear": case "cls":
                if (args.Count != 0) return "Usage: clear";
                ClearTerminal?.Invoke(); return string.Empty;
            case "help": case "--help": return Help(args);
            case "man": return Manual(args);
            case "history": return args.Count == 0 ? _historyProvider() : "Usage: history";
            case "whoami": return args.Count == 0 ? "admin" : "whoami: too many arguments.";
            case "neofetch": return args.Count == 0 ? TerminalMessageCatalog.NeofetchMessage : "Usage: neofetch";
            case "pwd": return args.Count == 0 ? _librarian.WorkingDirectory() : "Usage: pwd";
            case "cd": return args.Count <= 1 ? _librarian.ChangeDirectory(args.Count == 0 ? null : args[0]) : "Usage: cd [directory]";
            case "ls": return Ls(args);
            case "tree": return args.Count <= 1 ? _librarian.Tree(args.Count == 0 ? "." : args[0]) : "Usage: tree [directory]";
            case "find": return Find(args);
            case "mkdir": return Mkdir(args);
            case "rmdir": return args.Count == 0 ? "Usage: rmdir [directory]" : Many(args, _librarian.RemoveDirectory);
            case "touch": return args.Count == 0 ? "Usage: touch [filename]" : Many(args, _librarian.Touch);
            case "rm": return Rm(args);
            case "cat": return Cat(args);
            case "echo": return string.Join(" ", args);
            case "cp": return Copy(args);
            case "mv": return args.Count == 2 ? _librarian.Move(args[0], args[1]) : "Usage: mv [source] [destination]";
            case "stat": return args.Count == 1 ? _librarian.Stat(args[0]) : "Usage: stat [path]";
            case "basename": return Basename(args);
            case "dirname": return Dirname(args);
            case "grep": return Grep(args);
            case "head": return HeadTail(args, false);
            case "tail": return HeadTail(args, true);
            case "wc": return Wc(args);
            case "profiles": return args.Count == 0 ? _librarian.ListProfiles() : "Usage: profiles";
            case "mkprofile": return args.Count == 1 ? _librarian.CreateProfile(args[0]) : "Usage: mkprofile [profile_name]";
            case "useprofile":
                if (args.Count != 1) return "Usage: useprofile [profile_name]";
                string profileResult = _librarian.SelectProfile(args[0]);
                return profileResult;
            case "reset": return Reset(args);
            case "pstn": return Position(args, false);
            case "shift": return Position(args, true);
            case "colour": case "color": return Colour(args);
            case "sudo":
                if (args.Count != 1 || !args[0].Equals("-k", StringComparison.OrdinalIgnoreCase))
                    return "Usage: sudo -k";
                _stopProcessing = true;
                AdminSecurityCommandRequested?.Invoke("revoke");
                return string.Empty;
            case "passwd":
                if (args.Count != 0) return "Usage: passwd";
                _stopProcessing = true;
                AdminSecurityCommandRequested?.Invoke("passwd");
                return string.Empty;
            case "freemove":
                if (args.Count != 0) return "Usage: freemove";
                // Hand input ownership to the layout editor. Do not execute
                // later semicolon-chained statements while the terminal hides.
                _stopProcessing = true;
                FreeMoveRequested?.Invoke();
                return "Entering free-move layout editor...";
            case "vim": return ExecuteVim(args);
            case "design": return ExecuteDesign(args);
            default: return $"{command}: command not found.";
        }
    }

    private string ExecuteVim(List<string> args)
    {
        if (args.Count != 1)
            return "Usage: vim [filename]";
        if (!_librarian.TryOpenForEditing(args[0], out string content, out string error))
            return error;
        if (VimRequested is null)
            return "vim: editor interface is unavailable.";
        VimRequested.Invoke(args[0], content);
        return string.Empty;
    }

    private string ExecuteDesign(List<string> args)
    {
        if (args.Count == 0)
            return "Usage: design image ... | set <image-name> <property> <value>";

        if (args[0].Equals("image", StringComparison.OrdinalIgnoreCase))
            return ExecuteDesignImage(args.Skip(1).ToList());
        if (args[0].Equals("set", StringComparison.OrdinalIgnoreCase))
            return ExecuteDesignSet(args.Skip(1).ToList());

        return "Usage: design image ... | set <image-name> <property> <value>";
    }

    private string ExecuteDesignSet(List<string> args)
    {
        if (args.Count != 3)
            return "Usage: design set <image-name> <property> <value>";

        ImageDesign? image = _librarian.CurrentProfile.FindImageDesign(args[0]);
        if (image is null)
            return $"design: '{args[0]}' is not an imported image.";

        string property = args[1].ToLowerInvariant();
        string value = args[2];
        try
        {
            switch (property)
            {
                case "x": case "left": image.Left = ParseDesignDouble(value, property); break;
                case "y": case "top": image.Top = ParseDesignDouble(value, property); break;
                case "width":
                    image.Width = ParseDesignDouble(value, property);
                    if (image.Width <= 0) throw new ArgumentOutOfRangeException(property, "Width must be greater than zero.");
                    break;
                case "height":
                    image.Height = ParseDesignDouble(value, property);
                    if (image.Height <= 0) throw new ArgumentOutOfRangeException(property, "Height must be greater than zero.");
                    break;
                case "z": case "zindex":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int zIndex))
                        throw new FormatException("zindex must be a whole number.");
                    image.ZIndex = zIndex;
                    break;
                case "opacity":
                    image.Opacity = ParseDesignDouble(value, property);
                    if (image.Opacity is < 0 or > 1) throw new ArgumentOutOfRangeException(property, "Opacity must be between 0 and 1.");
                    break;
                case "cycle":
                    if (!TryParseBoolean(value, out bool cycle)) throw new FormatException("Use 'on' or 'off' for cycle.");
                    image.IncludeInBackgroundCycle = cycle;
                    break;
                default:
                    return "design set: properties for images are x, y, width, height, zindex, opacity and cycle.";
            }

            _librarian.NotifyProfileChanged();
            return $"design: {image.Name}.{property} updated.";
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            return $"design: {ex.Message}";
        }
    }

    private static double ParseDesignDouble(string value, string property)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) || !double.IsFinite(parsed))
            throw new FormatException($"{property} must be a finite number.");
        return parsed;
    }

    private string ExecuteDesignImage(List<string> args)
    {
        if (args.Count == 0)
            return "Usage: design image list|import|pick|paste|cycle|background|remove|background-import|background-pick ...";

        string action = args[0].ToLowerInvariant();
        Profile profile = _librarian.CurrentProfile;
        switch (action)
        {
            case "list":
                if (args.Count != 1) return "Usage: design image list";
                if (profile.ImageDesigns.Count == 0) return "No imported images in this profile.";
                return string.Join(Environment.NewLine, profile.ImageDesigns
                    .OrderBy(image => image.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(image => $"{image.Name}  {(image.IncludeInBackgroundCycle ? "cycle:on" : "cycle:off")}  {image.ImagePath}"));

            case "import":
            case "add":
                if (args.Count != 3) return "Usage: design image import <name> <image-file-path>";
                return ImportImageDesign(args[1], args[2]);

            case "pick":
                if (args.Count != 2) return "Usage: design image pick <name>";
                if (ValidateImageDesignName(profile, args[1]) is string pickError) return pickError;
                if (ImagePickRequested is null) return "design image: file picker is unavailable.";
                ImagePickRequested.Invoke(args[1], false);
                return string.Empty;

            case "paste":
                if (args.Count != 2) return "Usage: design image paste <name>";
                if (ValidateImageDesignName(profile, args[1]) is string pasteError) return pasteError;
                if (ImagePasteRequested is null) return "design image: clipboard import is unavailable.";
                ImagePasteRequested.Invoke(args[1]);
                return string.Empty;

            case "cycle":
                if (args.Count != 3 || !TryParseBoolean(args[2], out bool include))
                    return "Usage: design image cycle <name> <on|off>";
                ImageDesign? cycleImage = profile.FindImageDesign(args[1]);
                if (cycleImage is null) return $"design image: '{args[1]}' is not an imported image.";
                cycleImage.IncludeInBackgroundCycle = include;
                _librarian.NotifyProfileChanged();
                return $"design image: '{cycleImage.Name}' background-cycle inclusion {(include ? "enabled" : "disabled")}.";

            case "background":
                if (args.Count != 2) return "Usage: design image background <name>";
                ImageDesign? background = profile.FindImageDesign(args[1]);
                if (background is null || string.IsNullOrWhiteSpace(background.ImagePath) || !File.Exists(background.ImagePath))
                    return $"design image: '{args[1]}' is not a usable imported image.";
                if (SetBackgroundRequested is null) return "design image: background selection is unavailable.";
                try
                {
                    SetBackgroundRequested.Invoke(background.ImagePath);
                    return $"design image: '{background.Name}' is now the application background.";
                }
                catch (Exception ex) { return $"design image: could not set the background: {ex.Message}"; }

            case "remove":
                if (args.Count != 2) return "Usage: design image remove <name>";
                if (!profile.RemoveImageDesign(args[1], out ImageDesign? removed))
                    return $"design image: '{args[1]}' is not an imported image.";
                ImageAssetStore.DeleteIfUnused(removed!.ImagePath, _librarian.Children.OfType<Profile>());
                _librarian.NotifyProfileChanged();
                return $"design image: removed '{removed.Name}'.";

            case "background-import":
                if (args.Count != 2) return "Usage: design image background-import <image-file-path>";
                return ImportBackgroundImage(args[1]);

            case "background-pick":
                if (args.Count != 1) return "Usage: design image background-pick";
                if (ImagePickRequested is null) return "design image: file picker is unavailable.";
                ImagePickRequested.Invoke(profile.Name + "_background", true);
                return string.Empty;

            default:
                return "Usage: design image list|import|pick|paste|cycle|background|remove|background-import|background-pick ...";
        }
    }

    public string ImportImageDesign(string name, string sourcePath)
    {
        Profile profile = _librarian.CurrentProfile;
        string? validationError = ValidateImageDesignName(profile, name);
        if (validationError is not null) return validationError;

        string? importedPath = null;
        try
        {
            ImageDesign? existing = profile.FindImageDesign(name);
            string oldPath = existing?.ImagePath ?? string.Empty;
            bool wasSelectedBackground = existing is not null &&
                string.Equals(profile.BackgroundImagePath, oldPath, StringComparison.OrdinalIgnoreCase);

            importedPath = ImageAssetStore.ImportFile(sourcePath, name);
            profile.SetImageDesign(name, importedPath);
            if (wasSelectedBackground)
                SetBackgroundRequested?.Invoke(importedPath);
            ImageAssetStore.DeleteIfUnused(oldPath, _librarian.Children.OfType<Profile>());
            _librarian.NotifyProfileChanged();
            return existing is null
                ? $"design image: imported '{name}'. Use 'design image background {name}' to select it."
                : $"design image: updated '{name}'.";
        }
        catch (Exception ex)
        {
            if (importedPath is not null)
                ImageAssetStore.DeleteIfUnused(importedPath, _librarian.Children.OfType<Profile>());
            return $"design image: {ex.Message}";
        }
    }

    public string ImportBackgroundImage(string sourcePath)
    {
        Profile profile = _librarian.CurrentProfile;
        string? importedPath = null;
        try
        {
            importedPath = ImageAssetStore.ImportFile(sourcePath, profile.Name + "_background");
            if (SetBackgroundRequested is null)
            {
                ImageAssetStore.DeleteIfUnused(importedPath, _librarian.Children.OfType<Profile>());
                return "design image: background selection is unavailable.";
            }
            SetBackgroundRequested.Invoke(importedPath);
            ImageAssetStore.CleanupUnusedAssets(_librarian.Children.OfType<Profile>());
            return "design image: imported and selected as profile background. No image design created.";
        }
        catch (Exception ex)
        {
            if (importedPath is not null)
                ImageAssetStore.DeleteIfUnused(importedPath, _librarian.Children.OfType<Profile>());
            return $"design image: background import failed: {ex.Message}";
        }
    }

    private static string? ValidateImageDesignName(Profile profile, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "design image: an image name is required.";
        try { Data.ValidateName(name); }
        catch (ArgumentException ex) { return $"design image: {ex.Message}"; }
        ImageDesign? existing = profile.FindImageDesign(name);
        if (existing is not null) return null; // Existing image designs can be replaced.
        bool occupied = profile.Children.Any(item =>
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Title, name, StringComparison.OrdinalIgnoreCase));
        return occupied ? $"design image: '{name}' is already used by another profile item." : null;
    }

    private static bool TryParseBoolean(string value, out bool result)
    {
        if (value.Equals("on", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1")
        { result = true; return true; }
        if (value.Equals("off", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("false", StringComparison.OrdinalIgnoreCase) || value == "0")
        { result = false; return true; }
        result = false;
        return false;
    }

    private string Ls(List<string> args)
    {
        bool hidden = false, longFormat = false;
        string? path = null;
        foreach (string arg in args)
        {
            if (arg.StartsWith('-') && arg.Length > 1)
            {
                foreach (char flag in arg[1..])
                {
                    if (flag == 'a') hidden = true;
                    else if (flag == 'l') longFormat = true;
                    else return $"ls: invalid option '-{flag}'.";
                }
            }
            else if (path == null) path = arg;
            else return "Usage: ls [-al] [path]";
        }
        return _librarian.List(path ?? ".", hidden, longFormat);
    }

    private string Mkdir(List<string> args)
    {
        bool parents = false;
        var paths = new List<string>();
        foreach (string arg in args) { if (arg == "-p") parents = true; else if (arg.StartsWith('-')) return $"mkdir: unsupported option '{arg}'."; else paths.Add(arg); }
        return paths.Count == 0 ? "Usage: mkdir [-p] [directory ...]" : Many(paths, path => _librarian.CreateDirectory(path, parents));
    }

    private string Rm(List<string> args)
    {
        bool recursive = false, force = false;
        var paths = new List<string>();
        foreach (string arg in args)
        {
            if (arg.StartsWith('-') && arg.Length > 1)
            {
                foreach (char flag in arg[1..]) { if (flag == 'r' || flag == 'R') recursive = true; else if (flag == 'f') force = true; else return $"rm: invalid option '-{flag}'."; }
            }
            else paths.Add(arg);
        }
        return paths.Count == 0 ? "Usage: rm [-rf] [path ...]" : Many(paths, path => _librarian.Remove(path, recursive, force));
    }

    private string Cat(List<string> args)
    {
        if (args.Count == 0) return "Usage: cat [file ...]";
        var lines = new List<string>();
        foreach (string path in args)
            if (_librarian.TryReadFile(path, out string content, out string error)) lines.Add(content);
            else lines.Add(error);
        return string.Join(Environment.NewLine, lines);
    }

    private string Find(List<string> args)
    {
        string path = ".", pattern = "*"; bool pathSet = false;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] is "-name" or "-iname") { if (++i >= args.Count) return "find: missing search pattern."; pattern = args[i]; }
            else if (args[i].StartsWith('-')) return $"find: unsupported option '{args[i]}'.";
            else if (!pathSet) { path = args[i]; pathSet = true; }
            else return "Usage: find [path] [-name pattern]";
        }
        return _librarian.Find(path, pattern);
    }

    private string Basename(List<string> args)
    {
        if (args.Count != 1) return "Usage: basename [path]";
        string path = args[0].Replace('\\', '/').TrimEnd('/');
        if (path.Length == 0) return "/";
        return path.Split('/').Last();
    }

    private string Dirname(List<string> args)
    {
        if (args.Count != 1) return "Usage: dirname [path]";
        string path = args[0].Replace('\\', '/').TrimEnd('/');
        if (path.Length == 0) return "/";
        int slash = path.LastIndexOf('/');
        return slash < 0 ? "." : slash == 0 ? "/" : path[..slash];
    }

    private string Grep(List<string> args)
    {
        bool ignoreCase = false, numbers = false; int i = 0;
        while (i < args.Count && args[i].StartsWith('-'))
        {
            string option = args[i++]; if (option == "--") break;
            foreach (char flag in option[1..]) { if (flag == 'i') ignoreCase = true; else if (flag == 'n') numbers = true; else return $"grep: invalid option '-{flag}'."; }
        }
        if (args.Count - i < 2) return "Usage: grep [-in] [pattern] [file ...]";
        string pattern = args[i++]; var output = new List<string>();
        foreach (string path in args.Skip(i))
        {
            if (!_librarian.TryReadFile(path, out string content, out string error)) { output.Add(error); continue; }
            string[] lines = content.Split('\n');
            for (int line = 0; line < lines.Length; line++)
            {
                string value = lines[line].TrimEnd('\r');
                if (value.Contains(pattern, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    output.Add((numbers ? $"{line + 1}:" : string.Empty) + value);
            }
        }
        return string.Join(Environment.NewLine, output);
    }

    private string HeadTail(List<string> args, bool tail)
    {
        int count = 10; string? path = null;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] is "-n" or "--lines") { if (++i >= args.Count || !int.TryParse(args[i], out count) || count < 0) return "Invalid line count."; }
            else if (args[i].StartsWith('-') && int.TryParse(args[i][1..], out int shortCount)) { if (shortCount < 0) return "Invalid line count."; count = shortCount; }
            else if (path == null) path = args[i];
            else return "Only one filename is supported.";
        }
        if (path == null) return tail ? "Usage: tail [-n number] [file]" : "Usage: head [-n number] [file]";
        if (!_librarian.TryReadFile(path, out string content, out string error)) return error;
        string[] lines = content.Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0) lines = lines[..^1];
        return string.Join(Environment.NewLine, (tail ? lines.TakeLast(count) : lines.Take(count))).Replace("\r", string.Empty);
    }

    private string Wc(List<string> args)
    {
        bool showLines = false, showWords = false, showCharacters = false; var paths = new List<string>();
        foreach (string arg in args)
        {
            if (arg.StartsWith('-') && arg.Length > 1)
            {
                foreach (char flag in arg[1..]) { if (flag == 'l') showLines = true; else if (flag == 'w') showWords = true; else if (flag == 'c' || flag == 'm') showCharacters = true; else return $"wc: invalid option '-{flag}'."; }
            }
            else paths.Add(arg);
        }
        if (paths.Count == 0) return "Usage: wc [-lwm] [file ...]";
        if (!showLines && !showWords && !showCharacters) showLines = showWords = showCharacters = true;
        var output = new List<string>();
        foreach (string path in paths)
        {
            if (!_librarian.TryReadFile(path, out string content, out string error)) { output.Add(error); continue; }
            int lineCount = content.Count(c => c == '\n'); if (content.Length > 0 && !content.EndsWith('\n')) lineCount++;
            int words = Regex.Matches(content, @"\S+").Count; var values = new List<string>();
            if (showLines) values.Add(lineCount.ToString()); if (showWords) values.Add(words.ToString()); if (showCharacters) values.Add(content.Length.ToString());
            values.Add(path); output.Add(string.Join("\t", values));
        }
        return string.Join(Environment.NewLine, output);
    }

    private string Copy(List<string> args)
    {
        bool recursive = false;
        var paths = new List<string>();
        foreach (string arg in args)
        {
            if (arg == "-r" || arg == "-R") recursive = true;
            else if (arg.StartsWith('-')) return $"cp: unsupported option '{arg}'.";
            else paths.Add(arg);
        }
        return paths.Count == 2
            ? _librarian.Copy(paths[0], paths[1], recursive)
            : "Usage: cp [-r] [source] [destination]";
    }

    private string Reset(List<string> args)
    {
        if (args.Count == 0) return _librarian.ResetProfile();
        if (args.Count == 1 && args[0].Equals("--all", StringComparison.OrdinalIgnoreCase)) return _librarian.ResetFileSystem();
        if (args.Count == 1 && !args[0].StartsWith("-", StringComparison.Ordinal)) return _librarian.ResetProfile(args[0]);
        return "Usage: reset [profile_name] | reset --all";
    }

    private string Position(List<string> args, bool relative)
    {
        string command = relative ? "shift" : "pstn";
        string horizontalOption = relative ? "--dx" : "--x";
        string verticalOption = relative ? "--dy" : "--y";
        string usage = relative
            ? "Usage: shift <control> [--dx deltaX] [--dy deltaY]"
            : "Usage: pstn <control> [--x left] [--y top]";

        if (args.Count < 3) return usage;
        if (!Enum.TryParse(args[0], true, out UserInterface control) || !Enum.IsDefined(typeof(UserInterface), control))
            return $"{command}: '{args[0]}' is not a recognised control.";

        double? horizontal = null;
        double? vertical = null;
        // Keep compatibility with the early portable syntax: pstn <control> x y.
        if (args.Count == 3 && !args[1].StartsWith("--", StringComparison.Ordinal))
        {
            if (!TryParseFinite(args[1], out double x) || !TryParseFinite(args[2], out double y))
                return $"{command}: coordinates must be finite numbers.";
            horizontal = x;
            vertical = y;
        }
        else
        {
            for (int i = 1; i < args.Count; i++)
            {
                string option = args[i];
                bool isHorizontal = option.Equals(horizontalOption, StringComparison.OrdinalIgnoreCase);
                bool isVertical = option.Equals(verticalOption, StringComparison.OrdinalIgnoreCase);
                if (!isHorizontal && !isVertical) return $"{command}: unknown option '{option}'.";
                if ((isHorizontal && horizontal.HasValue) || (isVertical && vertical.HasValue))
                    return $"{command}: option '{option}' was supplied more than once.";
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    return $"{command}: missing value for '{option}'.";
                if (!TryParseFinite(args[++i], out double value))
                    return $"{command}: '{args[i]}' is not a valid finite coordinate.";
                if (isHorizontal) horizontal = value;
                else vertical = value;
            }
        }

        if (!horizontal.HasValue && !vertical.HasValue) return usage;
        try
        {
            Config config = _shiftManager.GetConfig(control);
            if (relative) _shiftManager.Shift(control, horizontal, vertical);
            else _shiftManager.SetPosition(control, horizontal, vertical);
            _librarian.NotifyProfileChanged();
            return $"{control}: left={config.Left:0.##}, top={config.Top:0.##}";
        }
        catch (Exception ex) { return $"{command}: {ex.Message}"; }
    }

    private static bool TryParseFinite(string text, out double value) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private string Colour(List<string> args)
    {
        const string usage = "Usage: colour <control> [--foreground colour] [--background colour] [--border colour] [--accent colour]";
        if (args.Count < 3) return usage;
        if (!Enum.TryParse(args[0], true, out UserInterface control) || !Enum.IsDefined(typeof(UserInterface), control))
            return $"colour: '{args[0]}' is not a recognised control.";

        string? foreground = null, background = null, border = null, accent = null;
        for (int i = 1; i < args.Count; i++)
        {
            string option = args[i].ToLowerInvariant();
            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                return $"colour: missing value for '{args[i]}'.";
            string value = args[++i];
            if (value.Length is not (7 or 9) || value[0] != '#' || !value.AsSpan(1).ToString().All(Uri.IsHexDigit))
                return $"colour: '{value}' must be #RRGGBB or #AARRGGBB.";
            switch (option)
            {
                case "--foreground": if (foreground != null) return "colour: duplicate --foreground."; foreground = value; break;
                case "--background": if (background != null) return "colour: duplicate --background."; background = value; break;
                case "--border": case "--borderbrush": if (border != null) return "colour: duplicate --border."; border = value; break;
                case "--accent": if (accent != null) return "colour: duplicate --accent."; accent = value; break;
                default: return $"colour: unknown option '{option}'.";
            }
        }

        try
        {
            Config config = _shiftManager.GetConfig(control);
            config.SetColours(foreground, background, border, accent);
            _librarian.NotifyProfileChanged();
            return $"colour: {control} colours updated.";
        }
        catch (Exception ex) { return $"colour: {ex.Message}"; }
    }

    private static string Many(IEnumerable<string> paths, Func<string, string> action) =>
        string.Join(Environment.NewLine, paths.Select(action).Where(x => !string.IsNullOrWhiteSpace(x)));

    private static string Help(List<string> args)
    {
        if (args.Count != 0) return "Usage: help";
        return string.Join(Environment.NewLine,
            "NavigationShurely terminal commands", "", "Terminal: help, man, history, whoami, neofetch, clear, exit, sudo -k, passwd",
            "Directories: pwd, cd, ls [-al], tree, find [path] [-name pattern], mkdir [-p], rmdir",
            "Files: touch, cat, echo, rm [-rf], cp [-r], mv, stat, basename, dirname, grep, head, tail, wc",
            "Profiles: profiles, mkprofile, useprofile, reset [profile_name|--all]",
            "Layout: pstn <control> [--x n] [--y n], shift <control> [--dx n] [--dy n], colour <control> [--foreground c] [--background c] [--border c] [--accent c], freemove",
            "Editor: vim <filename> (Normal / Insert / :command modes)",
            "Images: design image list|import|pick|paste|cycle|background|remove|background-import|background-pick; design set <name> <property> <value>",
            "Use quotes around arguments containing spaces. Use ; to chain commands and > or >> to redirect output.");
    }

    private static string Manual(List<string> args)
    {
        if (args.Count != 1) return "Usage: man [command]";
        return args[0].ToLowerInvariant() switch
        {
            "freemove" => "freemove\nEnters the interactive layout editor. Drag a surface to move it; hold Shift while dragging to resize; press Escape to return to the terminal.",
            "sudo" => "sudo -k\nPrompts for the revocation password and removes the saved admin grant for this OS account.",
            "passwd" => "passwd\nCreates or changes the revocation password. Password input is masked and excluded from terminal history.",
            "profiles" => "profiles\nLists every saved profile; the active profile is marked.",
            "mkprofile" => "mkprofile [name]\nCreates a new profile containing factory-default surface configurations.",
            "useprofile" => "useprofile [name]\nSwitches to a profile and makes it the working directory.",
            "reset" => "reset [profile_name|--all]\nRestores a profile's default configurations, or resets the entire virtual filesystem.",
            "pstn" => "pstn <control> [--x left] [--y top]\nSets one or both absolute coordinates.\nExample: pstn TitleBox --x 100 --y 90",
            "shift" => "shift <control> [--dx deltaX] [--dy deltaY]\nMoves a configured surface relative to its current position.\nExample: shift VerseBox --dx 30 --dy -10",
            "colour" => "colour <control> [--foreground colour] [--background colour] [--border colour] [--accent colour]\nSet one or more colours using #RRGGBB or #AARRGGBB.",
            "cp" => "cp [-r] <source> <destination>\nCopies a virtual file. Directories require -r.",
            "mv" => "mv <source> <destination>\nMoves or renames a virtual item.",
            "rm" => "rm [-rf] <path ...>\nRemoves virtual files; directories require -r. -f ignores missing paths.",
            "mkdir" => "mkdir [-p] <directory ...>\nCreates directories; -p creates missing parent directories.",
            "cd" => "cd [directory]\nChanges the virtual working directory. cd or cd ~ enters the active profile.",
            "ls" => "ls [-al] [path]\nLists virtual directory entries. -a includes dotfiles; -l shows type and content size.",
            "echo" => "echo [text ...]\nWrites its arguments to the terminal. Combine with > or >> to create/overwrite or append to a virtual file.",
            "vim" => "vim <filename>\nOpens a virtual file in the Vim-style editor. Use i to insert, Esc for Normal mode, :w to save, :q to quit, and :wq to save and quit. New files are created on :w.",
            "design" => "design image list\nLists imported image assets. import <name> <path> imports from a path; pick <name> opens the native file picker; paste <name> imports an image/file/path from the clipboard; cycle <name> on|off controls background cycling; background <name> selects it; remove <name> removes the profile reference; background-import <path> imports and selects a wallpaper; background-pick opens the file picker for a wallpaper.\ndesign set <name> <property> <value> changes image position/size/order: x, y, width, height, zindex, opacity, cycle.",
            _ => $"No manual entry for '{args[0]}'."
        };
    }
}
