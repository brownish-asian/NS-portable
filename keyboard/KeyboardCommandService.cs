using System;
using System.Collections.Generic;
using System.Linq;
using navigationshurely.profiling;

namespace navigationshurely.keyboard;

/// <summary>
/// Implements the user-facing key terminal command and coordinates the active
/// profile's keybindings.conf with the shared live MapService.
/// </summary>
public sealed class KeyboardCommandService : IDisposable
{
    private readonly Librarian _librarian;
    private readonly MapService _mapService;
    private readonly KeyboardConfigCodec _codec;
    private bool _disposed;

    public KeyboardConfigParseResult LastParseResult { get; private set; }

    public KeyboardCommandService(Librarian librarian, MapService mapService)
    {
        _librarian = librarian ?? throw new ArgumentNullException(nameof(librarian));
        _mapService = mapService ?? throw new ArgumentNullException(nameof(mapService));
        _codec = new KeyboardConfigCodec(mapService.Catalog);
        LastParseResult = _codec.Parse(_librarian.CurrentProfile.KeyboardConfigurationFile.Content);
        _mapService.LoadConfiguration(LastParseResult);
        _librarian.ProfileChanged += OnProfileChanged;
        _librarian.ProfileTextFileChanged += OnProfileTextFileChanged;
    }

    public string Execute(IReadOnlyList<string> args)
    {
        if (_disposed) return "key: keyboard command service is unavailable.";
        if (args is null || args.Count == 0)
            return "Usage: key list [--all|<context>] | show <action-id> | bind|set <action-id> <gesture> | unbind|reset <action-id> | reset --all | conflicts | reload | validate";

        try
        {
            string operation = args[0].ToLowerInvariant();
            return operation switch
            {
                "list" => List(args.Skip(1).ToArray()),
                "show" => Show(args.Skip(1).ToArray()),
                "bind" => Mutate(args.Skip(1).ToArray(), Mutation.Bind),
                "set" => Mutate(args.Skip(1).ToArray(), Mutation.Set),
                "unbind" => Mutate(args.Skip(1).ToArray(), Mutation.Unbind),
                "reset" => Reset(args.Skip(1).ToArray()),
                "conflicts" => Conflicts(args.Skip(1).ToArray()),
                "reload" => Reload(args.Skip(1).ToArray()),
                "validate" => Validate(args.Skip(1).ToArray()),
                _ => "key: unknown operation. Use 'key' or 'man key' for usage."
            };
        }
        catch (Exception ex)
        {
            // Configuration is an input boundary. A malformed file or invalid
            // gesture should report an explicit command error, never terminate
            // the application's input loop.
            return $"key: {ex.Message}";
        }
    }

    public string ReloadActiveProfileConfiguration()
    {
        Profile profile = _librarian.CurrentProfile;
        TextFile configuration = profile.KeyboardConfigurationFile;
        LastParseResult = _codec.Parse(configuration.Content);
        _mapService.LoadConfiguration(LastParseResult);
        int overridden = LastParseResult.Overrides.Count;
        return $"key: loaded {overridden} profile override(s) from {Profile.KeyboardConfigurationFileName}.";
    }

    private string List(string[] args)
    {
        bool includeUnbound = false;
        Context? filter = null;
        if (args.Length > 1) return "Usage: key list [--all|context]";
        if (args.Length == 1)
        {
            if (args[0].Equals("--all", StringComparison.OrdinalIgnoreCase))
                includeUnbound = true;
            else if (TryParseContext(args[0], out Context parsed))
                filter = parsed;
            else
                return $"key list: unknown context '{args[0]}'.";
        }

        var rows = new List<string>();
        foreach (ActionDefinition definition in _mapService.Catalog.Definitions
            .OrderBy(item => item.Id.Value, StringComparer.Ordinal))
        {
            IEnumerable<KeyBind> bindings = _mapService.ActiveMap.GetBindings(definition.Id);
            if (filter.HasValue)
                bindings = bindings.Where(binding => binding.Context == filter.Value);

            KeyBind[] selected = bindings.ToArray();
            if (!includeUnbound && selected.Length == 0) continue;

            string shortcuts = selected.Length == 0
                ? "(unbound)"
                : string.Join(", ", selected
                    .Select(binding => GestureParser.Format(binding.Gesture))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal));
            string contextText = filter?.ToString() ?? string.Join(", ",
                selected.Select(binding => binding.Context).Distinct().OrderBy(value => value));
            if (contextText.Length == 0) contextText = "—";
            rows.Add($"{definition.Id.Value}  [{contextText}]  {shortcuts}");
        }

        string heading = filter.HasValue
            ? $"Keyboard bindings in {filter.Value}:"
            : includeUnbound ? "All keyboard actions:" : "Configured keyboard actions:";
        return rows.Count == 0 ? $"{heading}{Environment.NewLine}(none)" : heading + Environment.NewLine + string.Join(Environment.NewLine, rows);
    }

    private string Show(string[] args)
    {
        if (args.Length != 1) return "Usage: key show <action-id>";
        ActionDefinition? definition = _mapService.Catalog.Find(args[0]);
        if (definition is null) return $"key show: unknown action '{args[0]}'.";

        var lines = new List<string>
        {
            $"Action: {definition.Id.Value}",
            $"Name: {definition.Name}",
            $"Category: {definition.Category}",
            $"Contexts: {string.Join(", ", definition.Contexts.OrderBy(value => value))}",
            "Configured bindings:"
        };

        KeyBind[] configured = _mapService.ActiveMap.GetBindings(definition.Id)
            .OrderBy(binding => binding.Context)
            .ThenBy(binding => GestureParser.Format(binding.Gesture), StringComparer.Ordinal)
            .ToArray();
        if (configured.Length == 0)
            lines.Add("  (unbound)");
        else
            lines.AddRange(configured.Select(binding =>
                $"  {binding.Context}: {GestureParser.Format(binding.Gesture)}"));

        lines.Add("Factory defaults:");
        if (definition.FactoryDefaultBindings.Count == 0)
            lines.Add("  (none)");
        else
            lines.AddRange(definition.FactoryDefaultBindings
                .OrderBy(binding => binding.Context)
                .ThenBy(binding => GestureParser.Format(binding.Gesture), StringComparer.Ordinal)
                .Select(binding => $"  {binding.Context}: {GestureParser.Format(binding.Gesture)}"));
        return string.Join(Environment.NewLine, lines);
    }

    private string Mutate(string[] args, Mutation mutation)
    {
        if (mutation is Mutation.Bind or Mutation.Set)
        {
            if (args.Length != 2)
                return mutation == Mutation.Bind
                    ? "Usage: key bind <action-id> <gesture>"
                    : "Usage: key set <action-id> <gesture>";
        }
        else if (args.Length != 1)
        {
            return mutation == Mutation.Unbind
                ? "Usage: key unbind <action-id>"
                : "Usage: key reset <action-id>";
        }

        ActionDefinition? definition = _mapService.Catalog.Find(args[0]);
        if (definition is null) return $"key: unknown action '{args[0]}'.";
        ActionId actionId = definition.Id;
        bool changed;
        string description;

        if (mutation == Mutation.Unbind)
        {
            changed = _mapService.RemoveActionBindings(actionId);
            description = $"'{actionId}' is now unbound.";
        }
        else if (mutation == Mutation.Set)
        {
            if (!GestureParser.TryParse(args[1], out Gesture gesture))
                return $"key set: malformed gesture '{args[1]}'.";
            KeyBind[] replacement = definition.Contexts
                .Select(context => new KeyBind(context, gesture, actionId))
                .ToArray();
            changed = _mapService.ReplaceActionBindings(actionId, replacement);
            description = $"'{actionId}' is now bound to {GestureParser.Format(gesture)} in its available contexts.";
        }
        else
        {
            if (!GestureParser.TryParse(args[1], out Gesture gesture))
                return $"key bind: malformed gesture '{args[1]}'.";

            var replacement = _mapService.ActiveMap.GetBindings(actionId).ToList();
            foreach (Context context in definition.Contexts)
            {
                if (!replacement.Any(binding => binding.Context == context && binding.Gesture == gesture))
                    replacement.Add(new KeyBind(context, gesture, actionId));
            }

            changed = _mapService.ReplaceActionBindings(actionId, replacement);
            description = $"Added {GestureParser.Format(gesture)} to '{actionId}'.";
        }

        if (!changed) return "key: the requested binding could not be applied.";
        SaveConfiguration();
        return description;
    }

    private string Reset(string[] args)
    {
        if (args.Length == 1 && args[0].Equals("--all", StringComparison.OrdinalIgnoreCase))
        {
            _mapService.ResetEntireMap();
            SaveConfiguration();
            return "key: all keyboard actions restored to factory defaults.";
        }
        if (args.Length != 1) return "Usage: key reset <action-id> | key reset --all";

        ActionDefinition? definition = _mapService.Catalog.Find(args[0]);
        if (definition is null) return $"key reset: unknown action '{args[0]}'.";
        if (!_mapService.ResetActionToFactoryDefault(definition.Id))
            return $"key reset: could not restore '{definition.Id}'.";
        SaveConfiguration();
        return $"key: '{definition.Id}' restored to factory defaults.";
    }

    private string Conflicts(string[] args)
    {
        if (args.Length != 0) return "Usage: key conflicts";
        IReadOnlyList<BindingConflict> conflicts = _mapService.DetectConflicts();
        if (conflicts.Count == 0) return "No keyboard binding conflicts detected.";

        var lines = new List<string> { "Keyboard binding conflicts:" };
        foreach (BindingConflict conflict in conflicts)
        {
            string contexts = string.Join(", ", conflict.Contexts);
            string participants = string.Join(", ", conflict.Bindings
                .Select(binding => binding.ActionId?.Value ?? "(consumed)")
                .Distinct(StringComparer.Ordinal));
            string winner = conflict.WinningBinding.ActionId?.Value ?? "(consumed)";
            lines.Add($"{GestureParser.Format(conflict.Gesture)} in {contexts}: {participants}; resolves to {winner}.");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private string Reload(string[] args)
    {
        if (args.Length != 0) return "Usage: key reload";
        return ReloadActiveProfileConfiguration();
    }

    private string Validate(string[] args)
    {
        if (args.Length != 0) return "Usage: key validate";
        LastParseResult = _codec.Parse(_librarian.CurrentProfile.KeyboardConfigurationFile.Content);
        if (LastParseResult.Issues.Count == 0)
            return "key: configuration syntax and action identifiers are valid.";

        return "Keyboard configuration issues:" + Environment.NewLine + string.Join(Environment.NewLine,
            LastParseResult.Issues.Select(issue => $"Line {issue.LineNumber}: {issue.Message}"));
    }

    private void SaveConfiguration()
    {
        string content = _codec.Serialize(_mapService.GetExplicitOverrides());
        _librarian.CurrentProfile.KeyboardConfigurationFile.Write(content);
        LastParseResult = _codec.Parse(content);
    }

    private void OnProfileChanged(Profile profile)
    {
        if (!_disposed)
            ReloadActiveProfileConfiguration();
    }

    private void OnProfileTextFileChanged(Profile profile, string fileName)
    {
        if (!_disposed && ReferenceEquals(profile, _librarian.CurrentProfile) &&
            string.Equals(fileName, Profile.KeyboardConfigurationFileName, StringComparison.Ordinal))
        {
            ReloadActiveProfileConfiguration();
        }
    }

    private static bool TryParseContext(string value, out Context context) =>
        Enum.TryParse(value, ignoreCase: true, out context) && Enum.IsDefined(typeof(Context), context);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _librarian.ProfileChanged -= OnProfileChanged;
        _librarian.ProfileTextFileChanged -= OnProfileTextFileChanged;
    }

    private enum Mutation { Bind, Set, Unbind }
}
