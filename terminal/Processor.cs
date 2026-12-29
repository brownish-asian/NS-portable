using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using navigationshurely.admininput;
using navigationshurely.data;
using navigationshurely.layout;
using navigationshurely.profiling;
using navigationshurely.keyboard;
using navigationshurely.click;

namespace navigationshurely.terminal;

/// <summary>Executes the supported terminal command set against the virtual filesystem.</summary>
public sealed class Processor
{
    private readonly Librarian _librarian;
    private readonly ShiftManager _shiftManager;
    private readonly Tokeniser _tokeniser = new();
    private readonly Func<string> _historyProvider;
    private readonly KeyboardCommandService? _keyboardCommandService;
    private readonly ClickConfigurationManager? _clickConfigurationManager;
    private bool _stopProcessing;
    private string _response = string.Empty;
    private sealed record PendingAliasChange(string Alias, int TargetReference, bool IsRemoval);
    private PendingAliasChange? _pendingAliasChange;

    // Bible data stays outside the terminal parser; MainViewModel supplies these
    // callbacks and persists the compact alias override after confirmation.
    public Func<bool>? AdminPrivilegeCheck { get; set; }
    public Func<int>? CurrentVerseReferenceProvider { get; set; }
    public Func<int, string>? VerseReferenceFormatter { get; set; }
    public Func<string, int?>? AliasReferenceLookup { get; set; }
    public Func<int, string?>? AliasForVerseLookup { get; set; }
    public Action<string, int>? AliasAssignmentHandler { get; set; }
    public Action<string>? AliasRemovalHandler { get; set; }

    public event Action? ExitTerminal;
    public event Action? ClearTerminal;
    public event Action? FreeMoveRequested;
    public event Action<string>? AdminSecurityCommandRequested;
    public event Action<string, string>? VimRequested;
    public event Action<string, bool>? ImagePickRequested;
    public event Action<string>? ImagePasteRequested;
    public event Action<string>? SetBackgroundRequested;
    public event Action<bool>? InstantSearchChanged;
    public event Action<bool>? ScrollWheelNavigationChanged;
    public event Action<int>? ScrollSpeedChanged;
    public event Action<bool>? AutomaticVerseFittingChanged;
    public bool InstantSearchEnabled { get; set; }
    public bool ScrollWheelNavigationEnabled { get; set; }
    public int ScrollSpeed { get; set; } = 1;
    public bool AutomaticVerseFittingEnabled { get; set; } = true;

    public Processor(
        Librarian librarian,
        Func<string>? historyProvider = null,
        KeyboardCommandService? keyboardCommandService = null,
        ClickConfigurationManager? clickConfigurationManager = null)
    {
        _librarian = librarian ?? throw new ArgumentNullException(nameof(librarian));
        _historyProvider = historyProvider ?? (() => string.Empty);
        _keyboardCommandService = keyboardCommandService;
        _clickConfigurationManager = clickConfigurationManager;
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
        if (_pendingAliasChange != null)
        {
            // The confirmation must be the only statement in this submission;
            // never let a trailing semicolon chain run after approving it.
            _stopProcessing = true;
            return HandlePendingAliasConfirmation(tokens);
        }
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
            case "key": return _keyboardCommandService?.Execute(args)
                ?? "key: keyboard configuration service is unavailable.";
            case "click": return _clickConfigurationManager?.Execute(args)
                ?? "click: click configuration service is unavailable.";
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
            case "animate": return ExecuteAnimate(args);
            case "alias": return ExecuteAlias(args);
            case "instant-search": case "instantsearch": case "isearch":
                return ExecuteFeatureToggle(args, "instant search", InstantSearchEnabled, value =>
                {
                    InstantSearchEnabled = value;
                    InstantSearchChanged?.Invoke(value);
                });
            case "scroll": case "scrollwheel": case "scroll-wheel": case "wheel":
                return ExecuteScroll(args);
            case "fitting":
                return ExecuteFitting(args);
            default: return $"{command}: command not found.";
        }
    }

    private string ExecuteFitting(List<string> args)
    {
        if (args.Count == 0 || (args.Count == 1 && args[0].Equals("status", StringComparison.OrdinalIgnoreCase)))
            return $"Verse fitting: {(AutomaticVerseFittingEnabled ? "auto" : "manual")}.";

        if (args.Count != 1)
            return "Usage: fitting auto|manual";

        bool enabled;
        if (args[0].Equals("auto", StringComparison.OrdinalIgnoreCase))
            enabled = true;
        else if (args[0].Equals("manual", StringComparison.OrdinalIgnoreCase))
            enabled = false;
        else
            return "Expected auto or manual.";

        AutomaticVerseFittingEnabled = enabled;
        AutomaticVerseFittingChanged?.Invoke(enabled);
        return $"Verse fitting set to {(enabled ? "auto" : "manual")}.";
    }

    private string ExecuteScroll(List<string> args)
    {
        if (args.Count == 0 || (args.Count == 1 && args[0].Equals("status", StringComparison.OrdinalIgnoreCase)))
            return $"Scroll-wheel navigation: {(ScrollWheelNavigationEnabled ? "enabled" : "disabled")}; speed: {ScrollSpeed}x.";

        if (args[0].Equals("speed", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Count == 1)
                return $"Scroll speed: {ScrollSpeed}x (range 1-20).";
            if (args.Count != 2 || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int speed) || speed is < 1 or > 20)
                return "Usage: scroll speed <1-20>";

            ScrollSpeed = speed;
            ScrollSpeedChanged?.Invoke(speed);
            return $"Scroll speed set to {speed}x.";
        }

        return ExecuteFeatureToggle(args, "scroll-wheel Bible navigation", ScrollWheelNavigationEnabled, value =>
        {
            ScrollWheelNavigationEnabled = value;
            ScrollWheelNavigationChanged?.Invoke(value);
        });
    }

    private static string ExecuteFeatureToggle(List<string> args, string featureName, bool currentValue, Action<bool> setValue)
    {
        if (args.Count == 0 || (args.Count == 1 && args[0].Equals("status", StringComparison.OrdinalIgnoreCase)))
            return $"{featureName}: {(currentValue ? "enabled" : "disabled")}.";
        if (args.Count != 1)
            return $"Usage: {(featureName == "instant search" ? "instant-search" : "scroll")} on|off|toggle|status";

        bool nextValue;
        if (args[0].Equals("on", StringComparison.OrdinalIgnoreCase) ||
            args[0].Equals("enable", StringComparison.OrdinalIgnoreCase) ||
            args[0].Equals("activate", StringComparison.OrdinalIgnoreCase) ||
            args[0].Equals("activated", StringComparison.OrdinalIgnoreCase)) nextValue = true;
        else if (args[0].Equals("off", StringComparison.OrdinalIgnoreCase) ||
                 args[0].Equals("disable", StringComparison.OrdinalIgnoreCase) ||
                 args[0].Equals("deactivate", StringComparison.OrdinalIgnoreCase) ||
                 args[0].Equals("deactivated", StringComparison.OrdinalIgnoreCase)) nextValue = false;
        else if (args[0].Equals("toggle", StringComparison.OrdinalIgnoreCase)) nextValue = !currentValue;
        else return "Expected on/activate, off/deactivate, toggle, or status.";

        setValue(nextValue);
        return $"{featureName}: {(nextValue ? "enabled" : "disabled")}.";
    }

    private string ExecuteVim(List<string> args)
    {
        if (args.Count != 1)
            return "Usage: vim [filename]";

        // These editable configuration files are profile-owned, not files in
        // /home itself. Make their short names resolve to the active profile
        // even when the shell's current directory is /home.
        string path = args[0].Equals(Profile.KeyboardConfigurationFileName, StringComparison.Ordinal) ||
                      args[0].Equals(Profile.ClickConfigurationFileName, StringComparison.Ordinal)
            ? "~/" + args[0]
            : args[0];
        if (!_librarian.TryOpenForEditing(path, out string content, out string error))
            return error;
        if (VimRequested is null)
            return "vim: editor interface is unavailable.";
        VimRequested.Invoke(path, content);
        return string.Empty;
    }

    private string ExecuteDesign(List<string> args)
    {
        if (args.Count == 0) return DesignUsage();
        string action = args[0].ToLowerInvariant();
        Profile profile = _librarian.CurrentProfile;

        switch (action)
        {
            case "list":
                if (args.Count != 1) return "Usage: design list";
                return profile.Designs.Count == 0
                    ? "No custom designs in this profile."
                    : string.Join(Environment.NewLine, profile.Designs.OrderBy(item => item.ZIndex)
                        .Select(item => $"{item.Name}  {item.Kind}  ({item.Left:0.##},{item.Top:0.##})  {item.Width:0.##}x{item.Height:0.##}  z={item.ZIndex}"));

            case "add":
                if (args.Count is not (3 or 4)) return "Usage: design add <name> <type> [text]";
                if (!TryParseDesignKind(args[2], out DesignKind kind))
                    return $"design: unsupported type '{args[2]}'. Use: {DesignKindsText()}";
                if (profile.FindDesign(args[1]) != null) return $"design: '{args[1]}' already exists.";
                try
                {
                    var created = new DesignElement(args[1], kind);
                    if (args.Count == 4) created.Text = args[3];
                    string result = profile.AddDesign(created);
                    if (!string.IsNullOrEmpty(result)) return result;
                    _librarian.NotifyProfileChanged();
                    return $"design: created {kind} '{created.Name}'.";
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                { return $"design: {ex.Message}"; }

            case "duplicate":
                if (args.Count != 3) return "Usage: design duplicate <existing-name> <new-name>";
                DesignElement? original = profile.FindDesign(args[1]);
                if (original is null) return $"design: '{args[1]}' does not exist.";
                try
                {
                    DesignElement duplicate = original.Clone(args[2]);
                    string result = profile.AddDesign(duplicate);
                    if (!string.IsNullOrEmpty(result)) return result;
                    _librarian.NotifyProfileChanged();
                    return $"design: duplicated '{original.Name}' as '{duplicate.Name}'.";
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                { return $"design: {ex.Message}"; }

            case "remove":
                if (args.Count != 2) return "Usage: design remove <name>";
                if (!profile.RemoveDesign(args[1], out DesignElement? removed))
                    return $"design: '{args[1]}' does not exist.";
                if (removed!.Kind == DesignKind.Image)
                    ImageAssetStore.DeleteIfUnused(removed.ImagePath, _librarian.Children.OfType<Profile>());
                _librarian.NotifyProfileChanged();
                return $"design: removed '{removed.Name}'.";

            case "set":
                if (args.Count != 4) return "Usage: design set <name> <property> <value>";
                DesignElement? element = profile.FindDesign(args[1]);
                if (element is null) return $"design: '{args[1]}' does not exist.";
                try
                {
                    SetDesignProperty(element, args[2], args[3]);
                    _librarian.NotifyProfileChanged();
                    return $"design: {element.Name}.{args[2]} updated.";
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or OverflowException)
                { return $"design: {ex.Message}"; }

            case "image":
                return ExecuteDesignImage(args.Skip(1).ToList());
            default:
                return DesignUsage();
        }
    }

    private static string DesignUsage() =>
        "Usage: design list | add <name> <type> [text] | duplicate <name> <new-name> | " +
        "remove <name> | set <name> <property> <value> | image <operation>";

    private static void SetDesignProperty(DesignElement element, string property, string value)
    {
        switch (property.ToLowerInvariant())
        {
            case "x": case "left": element.Left = ParseDesignDouble(value, property); break;
            case "y": case "top": element.Top = ParseDesignDouble(value, property); break;
            case "width": element.Width = ParseDesignDouble(value, property); break;
            case "height": element.Height = ParseDesignDouble(value, property); break;
            case "z": case "zindex": element.ZIndex = ParseDesignInteger(value, property); break;
            case "text": element.Text = value; break;
            case "foreground": case "fg": element.Foreground = value; break;
            case "background": case "fill": element.Background = value; break;
            case "border": case "stroke": element.Border = value; break;
            case "borderthickness": case "stroke-width": element.BorderThickness = ParseDesignDouble(value, property); break;
            case "corner": case "cornerradius": element.CornerRadius = ParseDesignDouble(value, property); break;
            case "fontsize": element.FontSize = ParseDesignDouble(value, property); break;
            case "opacity": element.Opacity = ParseDesignDouble(value, property); break;
            case "shadowcolor": element.ShadowColor = value; break;
            case "shadowblur": element.ShadowBlur = ParseDesignDouble(value, property); break;
            case "shadowdepth": element.ShadowDepth = ParseDesignDouble(value, property); break;
            case "value": element.Value = ParseDesignDouble(value, property); break;
            case "cycle":
                if (!TryParseBoolean(value, out bool include)) throw new FormatException("Use 'on' or 'off' for cycle.");
                element.IncludeInBackgroundCycle = include;
                break;
            default:
                throw new ArgumentException("Properties: x, y, width, height, zindex, text, foreground, background, border, borderthickness, corner, fontsize, opacity, shadowcolor, shadowblur, shadowdepth, value, cycle.");
        }
    }

    private static double ParseDesignDouble(string value, string property)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) || !double.IsFinite(parsed))
            throw new FormatException($"{property} must be a finite number.");
        return parsed;
    }

    private static int ParseDesignInteger(string value, string property)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            throw new FormatException($"{property} must be an integer.");
        return parsed;
    }

    private static bool TryParseDesignKind(string value, out DesignKind kind)
    {
        string normalized = value.Replace("-", string.Empty).Replace("_", string.Empty);
        if (normalized.Equals("textblock", StringComparison.OrdinalIgnoreCase)) normalized = "Text";
        if (normalized.Equals("scroll", StringComparison.OrdinalIgnoreCase) || normalized.Equals("scrollviewer", StringComparison.OrdinalIgnoreCase)) normalized = "ScrollView";
        if (normalized.Equals("ellipse", StringComparison.OrdinalIgnoreCase)) normalized = "Circle";
        if (normalized.Equals("imageview", StringComparison.OrdinalIgnoreCase)) normalized = "Image";
        if (normalized.Equals("tri", StringComparison.OrdinalIgnoreCase)) normalized = "Triangle";
        if (normalized.Equals("dropdown", StringComparison.OrdinalIgnoreCase)) normalized = "ComboBox";
        if (normalized.Equals("list", StringComparison.OrdinalIgnoreCase)) normalized = "ListBox";
        return Enum.TryParse(normalized, true, out kind) && Enum.IsDefined(typeof(DesignKind), kind);
    }

    private static string DesignKindsText() =>
        "rectangle, circle/ellipse, triangle, diamond, line, text/textblock, border, scrollview, image, button, textbox, checkbox, radiobutton, label, listbox, combobox, groupbox, progressbar, slider, panel";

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
                DesignElement? cycleImage = profile.FindImageDesign(args[1]);
                if (cycleImage is null) return $"design image: '{args[1]}' is not an imported image.";
                cycleImage.IncludeInBackgroundCycle = include;
                _librarian.NotifyProfileChanged();
                return $"design image: '{cycleImage.Name}' background-cycle inclusion {(include ? "enabled" : "disabled")}.";

            case "background":
                if (args.Count != 2) return "Usage: design image background <name>";
                DesignElement? background = profile.FindImageDesign(args[1]);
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
                if (!profile.RemoveImageDesign(args[1], out DesignElement? removed))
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
            DesignElement? existing = profile.FindImageDesign(name);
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
        DesignElement? existing = profile.FindImageDesign(name);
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
            string horizontalPosition = double.IsFinite(config.Right)
                ? $"right={config.Right:0.##}"
                : $"left={config.Left:0.##}";
            return $"{control}: {horizontalPosition}, top={config.Top:0.##}";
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

    private string ExecuteAnimate(List<string> args)
    {
        Profile profile = _librarian.CurrentProfile;
        if (args.Count == 0 || args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Count > 1) return "Usage: animate list";
            return profile.AnimationRules.Count == 0
                ? "No navigation animations configured."
                : string.Join(Environment.NewLine, profile.AnimationRules.Select(rule =>
                    $"{rule.Target} on {rule.Trigger} -> {rule.Effect} ({rule.DurationMs}ms)"));
        }

        string action = args[0].ToLowerInvariant();
        if (action is "remove" or "clear")
        {
            if (args.Count is not (2 or 3))
                return "Usage: animate remove <target> [trigger]";
            bool removed = profile.RemoveAnimationRule(args[1], args.Count == 3 ? args[2] : null);
            return removed ? "animate: rule(s) removed." : "animate: no matching rule was found.";
        }

        if (action != "add" || args.Count is not (4 or 5))
            return "Usage: animate add <target|all> <trigger|all> <fade|pulse|zoom|slide-left|slide-right|bounce|rotate> [duration-ms]";

        string target = args[1].Trim();
        string trigger = args[2].ToLowerInvariant();
        string effect = args[3].ToLowerInvariant();
        bool validTarget = target.Equals("all", StringComparison.OrdinalIgnoreCase) ||
            IsBuiltInAnimationTarget(target) || profile.FindDesign(target) != null;
        if (!validTarget)
            return $"animate: target '{target}' is not a built-in control or named custom design.";

        if (trigger != "all" && !Enum.GetNames(typeof(navigationshurely.normalmodels.State))
                .Any(name => name.Equals(trigger, StringComparison.OrdinalIgnoreCase)))
            return "animate: trigger must be all, b, c, v, s, query, filter or choice.";

        if (!AnimationRule.Effects.Contains(effect, StringComparer.Ordinal))
            return "animate: effects are fade, pulse, zoom, slide-left, slide-right, bounce and rotate.";

        int duration = 350;
        if (args.Count == 5 &&
            (!int.TryParse(args[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out duration) || duration is < 50 or > 10000))
            return "animate: duration must be an integer from 50 to 10000 milliseconds.";

        try
        {
            profile.SetAnimationRule(new AnimationRule(target, trigger, effect, duration));
            return $"animate: {target} will {effect} after {trigger} navigation commands ({duration}ms).";
        }
        catch (Exception ex)
        {
            return $"animate: {ex.Message}";
        }
    }

    private static bool IsBuiltInAnimationTarget(string value)
    {
        string[] names =
        ["titlebox", "translationbox", "versebox", "frequencybox", "aliasbox", "hintbox", "modebox",
         "rightlist", "bottomlist", "guidedhud", "guidedsearchbox", "bufferbox"];
        return names.Contains(value.Replace("_", string.Empty).Replace("-", string.Empty), StringComparer.OrdinalIgnoreCase);
    }

    private string ExecuteAlias(List<string> args)
    {
        if (AdminPrivilegeCheck?.Invoke() != true)
            return "Permission denied: alias changes require verified administrator privilege.";

        if (args.Count == 0)
            return "Usage: alias this <four-letter-alias> | alias <four-letter-alias> | alias remove <four-letter-alias>";

        if (args[0].Equals("remove", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Count != 2) return "Usage: alias remove <four-letter-alias>";
            string removeAlias = args[1].Trim().ToLowerInvariant();
            if (!AliasCatalogue.IsValidAlias(removeAlias))
                return "alias: the alias must contain exactly four lowercase letters.";
            int? existingReference = AliasReferenceLookup?.Invoke(removeAlias);
            if (!existingReference.HasValue) return $"alias: '{removeAlias}' does not exist.";

            _pendingAliasChange = new PendingAliasChange(removeAlias, existingReference.Value, true);
            // Keep the terminal open, but stop semicolon chaining so a trailing
            // `; y` cannot accidentally approve the destructive action.
            _stopProcessing = true;
            return $"Remove alias '{removeAlias}' from {FormatVerseReference(existingReference.Value)}? [y/n]";
        }

        string alias = args.Count == 2 && args[0].Equals("this", StringComparison.OrdinalIgnoreCase)
            ? args[1].Trim().ToLowerInvariant()
            : args.Count == 1 ? args[0].Trim().ToLowerInvariant() : string.Empty;
        if (!AliasCatalogue.IsValidAlias(alias))
            return "Usage: alias this <four-letter-alias> (or alias <four-letter-alias>)";
        if (CurrentVerseReferenceProvider == null || AliasAssignmentHandler == null ||
            AliasReferenceLookup == null || VerseReferenceFormatter == null)
            return "alias: Bible alias editing is unavailable in this terminal session.";

        int targetReference;
        try { targetReference = CurrentVerseReferenceProvider(); }
        catch (Exception ex) { return $"alias: could not read the current verse: {ex.Message}"; }
        int? previousReference = AliasReferenceLookup(alias);
        if (previousReference == targetReference)
            return $"alias: '{alias}' already points to {FormatVerseReference(targetReference)}.";

        string targetAlias = AliasForVerseLookup?.Invoke(targetReference) ?? string.Empty;
        _pendingAliasChange = new PendingAliasChange(alias, targetReference, false);
        _stopProcessing = true;
        string prompt = previousReference.HasValue
            ? $"Alias '{alias}' currently points to {FormatVerseReference(previousReference.Value)}. Replace it with {FormatVerseReference(targetReference)}?"
            : $"Add alias '{alias}' for {FormatVerseReference(targetReference)}?";
        if (!string.IsNullOrWhiteSpace(targetAlias) &&
            !string.Equals(targetAlias, alias, StringComparison.OrdinalIgnoreCase))
            prompt += $" This also replaces the current verse's alias '{targetAlias}'.";
        return prompt + " [y/n]";
    }

    private string HandlePendingAliasConfirmation(List<Token> tokens)
    {
        if (tokens.Count != 1 || tokens[0].Type != TokenType.Word)
            return "Please answer y or n to confirm the pending alias operation.";

        string answer = tokens[0].Value.ToLowerInvariant();
        if (answer is "n" or "no")
        {
            _pendingAliasChange = null;
            return "alias: operation cancelled.";
        }
        if (answer is not ("y" or "yes"))
            return "Please answer y or n to confirm the pending alias operation.";
        if (AdminPrivilegeCheck?.Invoke() != true)
        {
            _pendingAliasChange = null;
            return "Permission denied: administrator privilege is no longer active.";
        }

        PendingAliasChange pending = _pendingAliasChange
            ?? throw new InvalidOperationException("No alias operation is pending.");
        _pendingAliasChange = null;
        try
        {
            if (pending.IsRemoval)
            {
                if (AliasRemovalHandler == null) return "alias: removal is unavailable in this terminal session.";
                AliasRemovalHandler(pending.Alias);
                return $"alias: removed '{pending.Alias}'.";
            }
            if (AliasAssignmentHandler == null) return "alias: assignment is unavailable in this terminal session.";
            AliasAssignmentHandler(pending.Alias, pending.TargetReference);
            return $"alias: '{pending.Alias}' now points to {FormatVerseReference(pending.TargetReference)}.";
        }
        catch (Exception ex)
        {
            return $"alias: operation failed: {ex.Message}";
        }
    }

    private string FormatVerseReference(int encodedReference) =>
        VerseReferenceFormatter?.Invoke(encodedReference) ?? encodedReference.ToString(CultureInfo.InvariantCulture);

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
            "Keyboard: key list [--all|context], show <action-id>, bind|set <action-id> <gesture>, unbind|reset <action-id>, reset --all, conflicts, reload, validate",
            "Mouse clicks: click list | show [control] [left|right] | set <control> <left|right> <action> [argument] | clear <control> <left|right> | reset | reload | validate",
            "Layout: pstn <control> [--x n] [--y n], shift <control> [--dx n] [--dy n], colour <control> [--foreground c] [--background c] [--border c] [--accent c], freemove",
            "Editor: vim <filename> (Normal / Insert / :command modes; /pattern and ?pattern search, n/N repeat)",
            "Animations: animate list | add <target|all> <trigger|all> <effect> [duration-ms] | remove|clear <target> [trigger].",
            "Aliases: alias this <four-letter-alias> | alias <four-letter-alias> | alias remove <four-letter-alias> (verified administrator required).",
            "Designs: design list | add <name> <type> [text] | duplicate <name> <new-name> | remove <name> | set <name> <property> <value>",
            "Design types: rectangle, circle, triangle, diamond, line, text, border, scrollview, image, button, textbox, checkbox, radiobutton, label, listbox, combobox, groupbox, progressbar, slider, panel.",
            "Images: design image list|import|pick|paste|cycle|background|remove|background-import|background-pick.",
            "Instant search: instant-search [on|off|toggle|status] (aliases: instantsearch, isearch).",
            "Scroll-wheel navigation: scroll [on|off|toggle|status] | scroll speed [1-20] (aliases: scrollwheel, scroll-wheel, wheel).",
            "Verse text sizing: fitting [auto|manual|status]. Auto fits each new verse to the verse box; manual skips automatic fitting during navigation. Ctrl+R refits only the current verse; Ctrl+, decreases text size by 2 and Ctrl+. increases it by 2.",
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
            "key" => "key list [--all|context]\nLists configured keyboard actions, optionally including unbound actions or filtering by context.\nkey show <action-id>\nShows an action's name, contexts, configured bindings and factory defaults.\nkey bind <action-id> <gesture>\nAdds a gesture in every context available to the action.\nkey set <action-id> <gesture>\nReplaces the action's configured gestures.\nkey unbind <action-id>\nExplicitly removes all bindings for the action.\nkey reset <action-id> | key reset --all\nRestores one action or the complete factory keyboard map.\nkey conflicts | key reload | key validate\nLists collisions, reloads the active profile's keybindings.conf, or reports malformed directives and unresolved action IDs.\nGestures use physical Avalonia key names, such as Ctrl+T, Shift+OemQuestion, F2 or J. The profile file is editable with `vim keybindings.conf`.",
            "click" => "click list\nLists the active profile's left/right click bindings.\nclick show [control] [left|right]\nShows one control's mappings or one mouse-button mapping.\nclick set <control> <left|right> <action> [argument]\nSets or replaces one mapping. Actions: close, toggle-ui, toggle-hints, hide, switch-translation, font-increase <amount>, font-decrease <amount>, open-terminal, next-profile, switch-profile <profile-name>. Font increments are finite values from 0.1 to 100. Profile names must match the exact name shown by `profiles`; quote names containing spaces or shell punctuation (Tab completion inserts the quotes).\nclick clear <control> <left|right> | click reset\nRemoves one mapping or all mappings for the active profile. `click reload` reloads click.conf; `click validate` checks it. Edit `click.conf` with `vim click.conf`; valid saves activate immediately. Invalid edits keep the last valid bindings active until corrected. `open-terminal` still requires administrator verification for the current account. Controls: titlebox, translationbox, versebox, aliasbox, frequencybox and hintbox. Restore a hidden control by setting Visibility=Visible in its control .config file.",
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
            "vim" => "vim <filename>\nOpens a virtual file in the Vim-style editor. Use i to insert, Esc for Normal mode, /pattern to search forward, ?pattern to search backward, n/N to repeat the search, :w to save, :q to quit, and :wq to save and quit. New files are created on :w.",
            "design" => "list shows profile-owned visuals. add <name> <type> [text] creates one; duplicate <name> <new-name> copies it; remove <name> deletes it; set <name> <property> <value> changes x/left, y/top, width, height, z/zindex, text, foreground/fg, background/fill, border/stroke, borderthickness/stroke-width, corner/cornerradius, fontsize, opacity, shadowcolor, shadowblur, shadowdepth, value, or cycle. Supported types: rectangle, circle/ellipse, triangle, diamond, line, text/textblock, border, scrollview, image, button, textbox, checkbox, radiobutton, label, listbox, combobox, groupbox, progressbar, slider and panel.\nimage list|import|pick|paste|cycle|background|remove|background-import|background-pick manages imported images and profile wallpapers.",
            "instant-search" => "Enables or disables automatic Bible searches as a complete search draft changes. Usage: instant-search [on|off|toggle|status]; aliases: instantsearch, isearch.",
            "scroll" or "scrollwheel" or "scroll-wheel" or "wheel" => "scroll [on|off|toggle|status]\nscroll speed [1-20]\nWhen enabled, the mouse wheel navigates books, chapters or verses according to the active B/C/V navigation mode. Scrolling inside lists and ScrollViewers is left alone. Speed is a multiplier from 1 to 20. The older scrollwheel, scroll-wheel and wheel command names remain accepted as aliases.",
            "fitting" => "fitting [auto|manual|status]\nAuto (the default) fits each new verse to the verse box. Manual skips automatic fitting while verses change, keeping the current size for smooth rapid navigation. Ctrl+R explicitly refits the currently displayed verse without changing the selected fitting mode; in manual mode this is a one-off fit and the resulting size carries to later verses. Ctrl+, decreases the verse font by 2; Ctrl+. increases it by 2. All three shortcuts work in every main navigation and Search parser state.",
            "animate" => "animate list\nLists the active profile's navigation animation rules.\nanimate add <target|all> <trigger|all> <effect> [duration-ms]\nAdds or replaces a rule. Triggers: all, b, c, v, s, query, filter, choice. Effects: fade, pulse, zoom, slide-left, slide-right, bounce, rotate. Duration defaults to 350ms and must be 50-10000ms.\nanimate remove <target> [trigger] (also accepted: clear)\nRemoves a rule for a target, optionally limited to one trigger. Targets: titlebox, translationbox, versebox, frequencybox, aliasbox, hintbox, modebox, rightlist, bottomlist, guidedhud, guidedsearchbox, bufferbox, all, or a custom design name.",
            "alias" => "alias this <four-letter-alias> (or alias <four-letter-alias>)\nAssigns the alias to the currently displayed verse after a separate y/n confirmation.\nalias remove <four-letter-alias>\nRemoves an existing alias after confirmation. Requires verified administrator privilege. The four-letter alias must use lowercase a-z.",
            _ => $"No manual entry for '{args[0]}'."
        };
    }
}
