using System;
using System.Collections.Generic;
using System.Linq;

namespace navigationshurely.keyboard;

/// <summary>
/// Owns the factory-default and active keyboard maps. Mutations are atomic;
/// conflicting bindings are retained and resolved deterministically by Map.
/// </summary>
public sealed class MapService
{
    private readonly object _sync = new();
    private readonly ActionCatalog _catalog;
    private readonly Map _factoryDefaultMap;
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

        Map changed;
        lock (_sync)
        {
            changed = _activeMap.WithBindings(
                _activeMap.Bindings.Append(new KeyBind(context, gesture, actionId)));
            if (BindingsEqual(_activeMap, changed))
                return true;

            _activeMap = changed;
        }

        ActiveMapChanged?.Invoke(changed);
        return true;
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

    public bool ReplaceActionBindings(ActionId actionId, IEnumerable<KeyBind> replacements)
    {
        ArgumentNullException.ThrowIfNull(replacements);
        if (!_catalog.TryGet(actionId, out ActionDefinition? definition) || definition is null)
            return false;

        KeyBind[] proposed = replacements.ToArray();
        if (proposed.Any(binding => binding is null ||
            binding.ActionId != actionId ||
            !definition.Contexts.Contains(binding.Context)))
        {
            return false;
        }

        Map changed;
        lock (_sync)
        {
            changed = _activeMap.WithBindings(
                _activeMap.Bindings.Where(binding => binding.ActionId != actionId).Concat(proposed));
            if (BindingsEqual(_activeMap, changed))
                return true;

            _activeMap = changed;
        }

        ActiveMapChanged?.Invoke(changed);
        return true;
    }

    public bool RemoveActionBindings(ActionId actionId)
    {
        if (!_catalog.TryGet(actionId, out _))
            return false;

        Map changed;
        lock (_sync)
        {
            KeyBind[] remaining = _activeMap.Bindings
                .Where(binding => binding.ActionId != actionId)
                .ToArray();
            if (remaining.Length == _activeMap.Bindings.Count)
                return true;

            changed = _activeMap.WithBindings(remaining);
            _activeMap = changed;
        }

        ActiveMapChanged?.Invoke(changed);
        return true;
    }

    public bool ResetActionToFactoryDefault(ActionId actionId)
    {
        if (!_catalog.TryGet(actionId, out ActionDefinition? definition) || definition is null)
            return false;

        KeyBind[] defaults = definition.FactoryDefaultBindings
            .Select(binding => new KeyBind(binding.Context, binding.Gesture, definition.Id))
            .ToArray();

        return ReplaceActionBindings(actionId, defaults);
    }

    public void ResetEntireMap()
    {
        Map changed;
        lock (_sync)
        {
            if (BindingsEqual(_activeMap, _factoryDefaultMap))
                return;

            changed = _factoryDefaultMap;
            _activeMap = changed;
        }

        ActiveMapChanged?.Invoke(changed);
    }

    public IReadOnlyList<Gesture> GetConfiguredGestures(ActionId actionId) =>
        ActiveMap.GetConfiguredGestures(actionId);

    public IReadOnlyList<Gesture> GetEffectiveGestures(ActionId actionId, Context context) =>
        ActiveMap.GetEffectiveGestures(actionId, context);

    public IReadOnlyList<BindingConflict> DetectConflicts() => ActiveMap.GetConflicts();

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

    private static bool BindingsEqual(Map first, Map second)
    {
        if (first.Bindings.Count != second.Bindings.Count)
            return false;

        var firstKeys = first.Bindings
            .Select(binding => (binding.Context, binding.Gesture, binding.TargetKey))
            .ToHashSet();
        return second.Bindings.All(binding =>
            firstKeys.Contains((binding.Context, binding.Gesture, binding.TargetKey)));
    }
}
