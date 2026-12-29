using System;
using System.Collections.Generic;
using System.Linq;
using navigationshurely.profiling;

namespace navigationshurely.click;

/// <summary>
/// Owns the active profile's click.conf bindings, live reload and terminal
/// management commands. The view asks this service for the binding to run;
/// application actions remain in MainViewModel.
/// </summary>
public sealed class ClickConfigurationManager : IDisposable
{
    private readonly Librarian _librarian;
    private readonly ClickConfigurationCodec _codec = new();
    private readonly Dictionary<(UserInterface Control, ClickMouseButton Button), ClickBinding> _bindings = new();
    private Profile _activeProfile;
    private bool _disposed;

    public string LastLoadError { get; private set; } = string.Empty;
    public IReadOnlyList<ClickBinding> Bindings => _bindings.Values
        .OrderBy(binding => ClickConfigurationCodec.ControlName(binding.Control), StringComparer.Ordinal)
        .ThenBy(binding => binding.Button)
        .ToArray();

    public event Action? ConfigurationChanged;

    public ClickConfigurationManager(Librarian librarian)
    {
        _librarian = librarian ?? throw new ArgumentNullException(nameof(librarian));
        _activeProfile = _librarian.CurrentProfile;
        _ = _activeProfile.ClickConfigurationFile;
        _librarian.ProfileChanged += OnProfileChanged;
        _librarian.ProfileTextFileChanged += OnProfileTextFileChanged;
        ReloadActiveProfile(clearOnFailure: true, notify: false);
    }

    public bool TryGetBinding(UserInterface control, ClickMouseButton button, out ClickBinding binding) =>
        _bindings.TryGetValue((control, button), out binding!);

    public string Execute(IReadOnlyList<string> args)
    {
        if (_disposed)
            return "click: configuration service is unavailable.";
        if (args is null || args.Count == 0)
            return Usage;

        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "list" => args.Count == 1 ? FormatBindings() : "Usage: click list",
                "show" => Show(args.Skip(1).ToArray()),
                "set" => Set(args.Skip(1).ToArray()),
                "clear" => Clear(args.Skip(1).ToArray()),
                "reset" => Reset(args.Skip(1).ToArray()),
                "reload" => Reload(args.Skip(1).ToArray()),
                "validate" => Validate(args.Skip(1).ToArray()),
                "help" => args.Count == 1 ? Usage : "Usage: click help",
                _ => "click: unknown option. Use 'click' or 'man click' for usage."
            };
        }
        catch (Exception ex)
        {
            return $"click: {ex.Message}";
        }
    }

    public bool ReloadActiveProfileConfiguration(out string error)
    {
        bool loaded = ReloadActiveProfile(clearOnFailure: false, notify: true);
        error = LastLoadError;
        return loaded;
    }

    private string Show(string[] args)
    {
        if (args.Length == 0)
            return FormatBindings();
        if (args.Length is not (1 or 2))
            return "Usage: click show [control] [left|right]";
        if (!ClickConfigurationCodec.TryParseControl(args[0], out UserInterface control))
            return $"click show: unknown control '{args[0]}'.";
        if (args.Length == 1)
        {
            var rows = new List<string>();
            foreach (ClickMouseButton button in Enum.GetValues(typeof(ClickMouseButton)))
                rows.Add(FormatOne(control, button));
            return string.Join(Environment.NewLine, rows);
        }
        if (!ClickConfigurationCodec.TryParseButton(args[1], out ClickMouseButton selectedButton))
            return $"click show: unknown mouse button '{args[1]}'. Use left or right.";
        return FormatOne(control, selectedButton);
    }

    private string Set(string[] args)
    {
        if (!ClickConfigurationCodec.TryCreateBinding(args, out ClickBinding? binding, out string error))
            return $"click set: {error}\nUsage: click set <control> <left|right> <action> [argument]";

        ClickBinding newBinding = binding!;
        if (newBinding.Action == ClickActionKind.SwitchProfile &&
            !_librarian.Children.OfType<Profile>().Any(profile =>
                string.Equals(profile.Name, newBinding.ProfileName, StringComparison.Ordinal)))
        {
            return $"click set: profile '{newBinding.ProfileName}' does not exist. Use the exact profile name shown by 'profiles'.";
        }

        ClickBinding[] next = _bindings.Values
            .Where(existing => existing.Control != newBinding.Control || existing.Button != newBinding.Button)
            .Append(newBinding)
            .ToArray();
        string writeResult = WriteBindings(next);
        if (!string.IsNullOrEmpty(writeResult))
            return $"click set: {writeResult}";

        return $"click: {ClickConfigurationCodec.ControlName(newBinding.Control)} {ClickConfigurationCodec.ButtonName(newBinding.Button)} is now bound to {Describe(newBinding)}.";
    }

    private string Clear(string[] args)
    {
        if (args.Length != 2)
            return "Usage: click clear <control> <left|right>";
        if (!ClickConfigurationCodec.TryParseControl(args[0], out UserInterface control))
            return $"click clear: unknown control '{args[0]}'.";
        if (!ClickConfigurationCodec.TryParseButton(args[1], out ClickMouseButton button))
            return $"click clear: unknown mouse button '{args[1]}'. Use left or right.";
        if (!_bindings.ContainsKey((control, button)))
            return $"click: {ClickConfigurationCodec.ControlName(control)} {ClickConfigurationCodec.ButtonName(button)} has no binding.";

        ClickBinding[] next = _bindings.Values
            .Where(existing => existing.Control != control || existing.Button != button)
            .ToArray();
        string writeResult = WriteBindings(next);
        return string.IsNullOrEmpty(writeResult)
            ? $"click: cleared {ClickConfigurationCodec.ControlName(control)} {ClickConfigurationCodec.ButtonName(button)}."
            : $"click clear: {writeResult}";
    }

    private string Reset(string[] args)
    {
        if (args.Length != 0)
            return "Usage: click reset";
        string writeResult = WriteBindings(Array.Empty<ClickBinding>());
        return string.IsNullOrEmpty(writeResult)
            ? "click: all bindings were cleared for the active profile."
            : $"click reset: {writeResult}";
    }

    private string Reload(string[] args)
    {
        if (args.Length != 0)
            return "Usage: click reload";
        bool loaded = ReloadActiveProfile(clearOnFailure: false, notify: true);
        return loaded
            ? $"click: loaded {_bindings.Count} binding(s) from {Profile.ClickConfigurationFileName}."
            : $"click reload: {LastLoadError} Active bindings were left unchanged.";
    }

    private string Validate(string[] args)
    {
        if (args.Length != 0)
            return "Usage: click validate";
        string content = _librarian.CurrentProfile.ClickConfigurationFile.Content;
        if (!_codec.TryParse(content, out IReadOnlyList<ClickBinding> parsed, out string error))
            return $"click validate: {error}";

        string? referenceError = ValidateProfileReferences(parsed);
        if (referenceError is not null)
            return $"click validate: {referenceError}";
        return $"click: {Profile.ClickConfigurationFileName} is valid ({parsed.Count} binding(s)).";
    }

    private string WriteBindings(IEnumerable<ClickBinding> bindings)
    {
        string content = _codec.Serialize(bindings);
        string result = _librarian.WriteFile($"~/{Profile.ClickConfigurationFileName}", content);
        if (!string.IsNullOrEmpty(result))
            return result;
        return string.Empty;
    }

    private bool ReloadActiveProfile(bool clearOnFailure, bool notify)
    {
        TextFile file = _librarian.CurrentProfile.ClickConfigurationFile;
        bool parsedSuccessfully = _codec.TryParse(
            file.Content,
            out IReadOnlyList<ClickBinding> parsed,
            out string error);

        if (parsedSuccessfully)
        {
            string? referenceError = ValidateProfileReferences(parsed);
            if (referenceError is not null)
                error = referenceError;
        }

        bool valid = parsedSuccessfully && string.IsNullOrEmpty(error);
        if (valid)
        {
            _bindings.Clear();
            foreach (ClickBinding binding in parsed)
                _bindings[(binding.Control, binding.Button)] = binding;
        }
        else if (clearOnFailure)
        {
            _bindings.Clear();
        }

        LastLoadError = valid ? string.Empty : error;
        if (notify)
            ConfigurationChanged?.Invoke();
        return valid;
    }

    private string? ValidateProfileReferences(IEnumerable<ClickBinding> bindings)
    {
        foreach (ClickBinding binding in bindings)
        {
            if (binding.Action != ClickActionKind.SwitchProfile)
                continue;
            bool exists = _librarian.Children.OfType<Profile>().Any(profile =>
                string.Equals(profile.Name, binding.ProfileName, StringComparison.Ordinal));
            if (!exists)
                return $"Binding for {ClickConfigurationCodec.ControlName(binding.Control)} {ClickConfigurationCodec.ButtonName(binding.Button)} refers to missing profile '{binding.ProfileName}'.";
        }
        return null;
    }

    private string FormatBindings()
    {
        var rows = new List<string> { $"Click bindings — {_librarian.CurrentProfile.Name}:" };
        if (_bindings.Count == 0)
            rows.Add("  (none configured)");
        else
        {
            foreach (ClickBinding binding in Bindings)
            {
                rows.Add($"  {ClickConfigurationCodec.ControlName(binding.Control),-16} {ClickConfigurationCodec.ButtonName(binding.Button),-5} {Describe(binding)}");
            }
        }
        if (!string.IsNullOrEmpty(LastLoadError))
            rows.Add($"  Warning: {LastLoadError}");
        return string.Join(Environment.NewLine, rows);
    }

    private string FormatOne(UserInterface control, ClickMouseButton button) =>
        _bindings.TryGetValue((control, button), out ClickBinding? binding)
            ? $"{ClickConfigurationCodec.ControlName(control)} {ClickConfigurationCodec.ButtonName(button)}: {Describe(binding)}"
            : $"{ClickConfigurationCodec.ControlName(control)} {ClickConfigurationCodec.ButtonName(button)}: (unbound)";

    private static string Describe(ClickBinding binding)
    {
        string action = ClickConfigurationCodec.ActionName(binding.Action);
        if (binding.Amount.HasValue)
            return $"{action} {binding.Amount.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}";
        if (!string.IsNullOrWhiteSpace(binding.ProfileName))
            return $"{action} \"{binding.ProfileName}\"";
        return action;
    }

    private void OnProfileChanged(Profile profile)
    {
        if (_disposed)
            return;

        // Librarian also raises ProfileChanged for ordinary .config edits.
        // Preserve the last-known-good click map for those same-profile edits;
        // only a real profile switch should clear bindings on an invalid file.
        bool switchedProfile = !ReferenceEquals(_activeProfile, profile);
        _activeProfile = profile;
        ReloadActiveProfile(clearOnFailure: switchedProfile, notify: true);
    }

    private void OnProfileTextFileChanged(Profile profile, string fileName)
    {
        if (_disposed || !ReferenceEquals(profile, _librarian.CurrentProfile) ||
            !string.Equals(fileName, Profile.ClickConfigurationFileName, StringComparison.Ordinal))
            return;

        ReloadActiveProfile(clearOnFailure: false, notify: true);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _librarian.ProfileChanged -= OnProfileChanged;
        _librarian.ProfileTextFileChanged -= OnProfileTextFileChanged;
    }

    private const string Usage =
        "click list | show [control] [left|right] | set <control> <left|right> <action> [argument] | clear <control> <left|right> | reset | reload | validate\n" +
        "Controls: titlebox, translationbox, versebox, aliasbox, frequencybox, hintbox.\n" +
        "Actions: close, toggle-ui, toggle-hints, hide, switch-translation, font-increase <amount>, font-decrease <amount>, open-terminal, next-profile, switch-profile <profile-name>. Font amounts are points (0.1-100); quote profile names containing spaces or shell punctuation.\n" +
        "Examples: click set titlebox left toggle-ui | click set titlebox right open-terminal | click set versebox left font-increase 2.\n" +
        "Edit the active profile's click.conf with 'vim click.conf'; valid saves activate immediately. open-terminal still requires administrator verification.";
}
