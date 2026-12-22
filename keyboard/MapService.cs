using System;
using System.Collections.Generic;
using System.Linq;

namespace navigationshurely.keyboard;

/// <summary>
/// Owns the factory-default and active keyboard maps. Profile configuration
/// overrides are retained independently from the immutable resolved Map.
/// Conflicts are allowed and resolved deterministically by Map.
/// </summary>
public sealed class MapService
{
    private readonly object _sync = new();
    private readonly ActionCatalog _catalog;
    private readonly Map _factoryDefaultMap;
    private readonly Dictionary<ActionId, KeyBind[]> _explicitOverrides = new();
    private Map _activeMap;

    public event Action<Map>? ActiveMapChanged;

    public ActionCatalog Catalog => _catalog;

    public Map ActiveMap
    {
        get
        {
            lock (_sync)
                return _activeMap;
        }
    }

    public Map FactoryDefaultMap => _factoryDefaultMap;

    public MapService(ActionCatalog? catalog = null)
    {
        _catalog = catalog ?? ActionCatalog.Default;
        KeyBind[] defaults = _catalog.Definitions
            .SelectMany(definition => definition.FactoryDefaultBindings.Select(binding =>
                new KeyBind(binding.Context, binding.Gesture, definition.Id)))
            .ToArray();

        _factoryDefaultMap = new Map(defaults);
        _activeMap = _factoryDefaultMap;
    }

    public Map GetFactoryDefaultMap() => _factoryDefaultMap;
    public Map GetActiveMap() => ActiveMap;

    public KeyBind? FindBinding(Context context, Gesture gesture)
    {
        ActiveMap.TryResolve(new KeyboardContext(context), gesture, out KeyBind? binding);
        return binding;
    }

    public IReadOnlyDictionary<ActionId, IReadOnlyList<KeyBind>> GetExplicitOverrides()
    {
        lock (_sync)
        {
            return _explicitOverrides.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<KeyBind>)Array.AsReadOnly(pair.Value.ToArray()));
        }
    }

    /// <summary>Applies a parsed profile configuration in one atomic map update.</summary>
    public void LoadConfiguration(KeyboardConfigParseResult configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var proposed = new Dictionary<ActionId, KeyBind[]>();
        foreach ((ActionId actionId, IReadOnlyList<KeyBind> bindings) in configuration.Overrides)
        {
            if (!_catalog.TryGet(actionId, out ActionDefinition? definition) || definition is null)
                continue;
            KeyBind[] supplied = bindings.ToArray();
            if (supplied.Any(binding => binding.ActionId != actionId || !definition.Contexts.Contains(binding.Context)))
                continue;
            proposed[actionId] = supplied;
        }

        Map changed;
        bool mapChanged;
        lock (_sync)
        {
            mapChanged = !OverridesEqual(_explicitOverrides, proposed);
            _explicitOverrides.Clear();
            foreach ((ActionId actionId, KeyBind[] bindings) in proposed)
                _explicitOverrides.Add(actionId, bindings);

            changed = BuildActiveMap(_explicitOverrides);
            mapChanged |= !BindingsEqual(_activeMap, changed);
            _activeMap = changed;
        }

        if (mapChanged)
            ActiveMapChanged?.Invoke(changed);
    }

    public bool TryAddBinding(Context context, Gesture gesture, ActionId actionId, out string? error)
    {
        error = ValidateActionContext(context, actionId);
        if (error is not null)
            return false;

        if (!Gesture.TryCreate(gesture.Key, gesture.Modifiers, out _))
        {
            error = "Invalid physical key gesture.";
            return false;
        }

        KeyBind[] replacement = ActiveMap.GetBindings(actionId).ToArray();
        if (!replacement.Any(binding => binding.Context == context && binding.Gesture == gesture))
            replacement = replacement.Append(new KeyBind(context, gesture, actionId)).ToArray();
        return ReplaceActionBindings(actionId, replacement);
    }

    public bool AddBinding(Context context, Gesture gesture, ActionId actionId) =>
        TryAddBinding(context, gesture, actionId, out _);

    /// <summary>
    /// Safe configuration-boundary overload. Invalid text is rejected without
    /// inventing a replacement gesture or changing the active map.
    /// </summary>
    public bool TryAddBinding(Context context, string gestureSpecification, ActionId actionId, out string? error)
    {
        if (!GestureParser.TryParse(gestureSpecification, out Gesture gesture))
        {
            error = $"Invalid gesture specification: '{gestureSpecification}'.";
            return false;
        }

        return TryAddBinding(context, gesture, actionId, out error);
    }

    /// <summary>
    /// Replaces one action's explicit profile override. An empty collection is
    /// retained as an explicit unbind, not treated as a request for defaults.
    /// </summary>
    public bool ReplaceActionBindings(ActionId actionId, IEnumerable<KeyBind> replacements)
    {
        ArgumentNullException.ThrowIfNull(replacements);
        if (!_catalog.TryGet(actionId, out ActionDefinition? definition) || definition is null)
            return false;

        KeyBind[] proposed = replacements.ToArray();
        if (proposed.Any(binding => binding is null ||
            binding.ActionId != actionId ||
            !definition.Contexts.Contains(binding.Context) ||
            !Gesture.TryCreate(binding.Gesture.Key, binding.Gesture.Modifiers, out _)))
        {
            return false;
        }

        Map changed;
        bool mapChanged;
        lock (_sync)
        {
            KeyBind[]? existingOverride = _explicitOverrides.TryGetValue(actionId, out KeyBind[]? current)
                ? current
                : null;
            mapChanged = existingOverride is null || !BindingSetsEqual(existingOverride, proposed);
            _explicitOverrides[actionId] = proposed;

            changed = BuildActiveMap(_explicitOverrides);
            mapChanged |= !BindingsEqual(_activeMap, changed);
            _activeMap = changed;
        }

        if (mapChanged)
            ActiveMapChanged?.Invoke(changed);
        return true;
    }

    public bool RemoveActionBindings(ActionId actionId)
    {
        if (!_catalog.TryGet(actionId, out _))
            return false;
        return ReplaceActionBindings(actionId, Array.Empty<KeyBind>());
    }

    /// <summary>Removes an action override so its exact factory map is restored.</summary>
    public bool ResetActionToFactoryDefault(ActionId actionId)
    {
        if (!_catalog.TryGet(actionId, out _))
            return false;

        Map changed;
        bool mapChanged;
        lock (_sync)
        {
            bool hadOverride = _explicitOverrides.Remove(actionId);
            changed = BuildActiveMap(_explicitOverrides);
            mapChanged = !BindingsEqual(_activeMap, changed);
            _activeMap = changed;
            if (!hadOverride && !mapChanged)
                return true;
        }

        if (mapChanged)
            ActiveMapChanged?.Invoke(changed);
        return true;
    }

    /// <summary>Clears every profile override and restores the factory map.</summary>
    public void ResetEntireMap()
    {
        Map changed;
        bool mapChanged;
        lock (_sync)
        {
            _explicitOverrides.Clear();
            changed = _factoryDefaultMap;
            mapChanged = !BindingsEqual(_activeMap, changed);
            _activeMap = changed;
        }

        if (mapChanged)
            ActiveMapChanged?.Invoke(changed);
    }

    public IReadOnlyList<Gesture> GetConfiguredGestures(ActionId actionId) =>
        ActiveMap.GetConfiguredGestures(actionId);

    public IReadOnlyList<Gesture> GetEffectiveGestures(ActionId actionId, Context context) =>
        ActiveMap.GetEffectiveGestures(actionId, context);

    public IReadOnlyList<BindingConflict> DetectConflicts() => ActiveMap.GetConflicts();

    private Map BuildActiveMap(IReadOnlyDictionary<ActionId, KeyBind[]> overrides)
    {
        IEnumerable<KeyBind> retained = _factoryDefaultMap.Bindings
            .Where(binding => !binding.ActionId.HasValue || !overrides.ContainsKey(binding.ActionId.Value));
        IEnumerable<KeyBind> configured = overrides.Values.SelectMany(bindings => bindings);
        return new Map(retained.Concat(configured));
    }

    private string? ValidateActionContext(Context context, ActionId actionId)
    {
        if (!Enum.IsDefined(typeof(Context), context))
            return "Unknown keyboard context.";
        if (!_catalog.TryGet(actionId, out ActionDefinition? definition) || definition is null)
            return $"Unknown keyboard action '{actionId}'.";
        if (!definition.Contexts.Contains(context))
            return $"Action '{actionId}' is not available in context '{context}'.";

        return null;
    }

    private static bool BindingSetsEqual(IReadOnlyCollection<KeyBind> first, IReadOnlyCollection<KeyBind> second)
    {
        if (first.Count != second.Count) return false;
        var firstKeys = first.Select(binding => (binding.Context, binding.Gesture, binding.TargetKey)).ToHashSet();
        return second.All(binding => firstKeys.Contains((binding.Context, binding.Gesture, binding.TargetKey)));
    }

    private static bool OverridesEqual(
        IReadOnlyDictionary<ActionId, KeyBind[]> first,
        IReadOnlyDictionary<ActionId, KeyBind[]> second)
    {
        if (first.Count != second.Count) return false;
        return first.All(pair => second.TryGetValue(pair.Key, out KeyBind[]? bindings) &&
            BindingSetsEqual(pair.Value, bindings));
    }

    private static bool BindingsEqual(Map first, Map second) =>
        BindingSetsEqual(first.Bindings, second.Bindings);
}
