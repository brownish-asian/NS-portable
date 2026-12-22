using System;
using System.Collections.Generic;
using System.Linq;

namespace navigationshurely.keyboard;

/// <summary>
/// An immutable snapshot of keyboard bindings with dictionary indexes for
/// context/gesture lookup and action-based editing.
/// </summary>
public sealed class Map
{
    private readonly IReadOnlyList<KeyBind> _bindings;
    private readonly Dictionary<(Context Context, Gesture Gesture), KeyBind[]> _byContextAndGesture;
    private readonly Dictionary<ActionId, KeyBind[]> _byAction;

    public IReadOnlyList<KeyBind> Bindings => _bindings;

    public Map(IEnumerable<KeyBind> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);

        KeyBind[] supplied = bindings.ToArray();
        if (supplied.Any(binding => binding is null))
            throw new ArgumentException("A keyboard map cannot contain null bindings.", nameof(bindings));

        KeyBind[] normalized = supplied
            .GroupBy(binding => (binding.Context, binding.Gesture, binding.TargetKey))
            .Select(group => group.First())
            .ToArray();

        _bindings = Array.AsReadOnly(normalized);
        _byContextAndGesture = normalized
            .GroupBy(binding => (binding.Context, binding.Gesture))
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(binding => binding.TargetKey, StringComparer.Ordinal).ToArray());
        _byAction = normalized
            .Where(binding => binding.ActionId.HasValue)
            .GroupBy(binding => binding.ActionId!.Value)
            .ToDictionary(group => group.Key, group => group.ToArray());
    }

    /// <summary>
    /// Resolves global MainApplication bindings before the requested local
    /// context. Conflicts within a scope are resolved by ordinal target ID.
    /// </summary>
    public bool TryResolve(KeyboardContext context, Gesture gesture, out KeyBind? binding)
    {
        if (context.IncludeMainApplicationBindings && context.Value != Context.MainApplication &&
            TryGetExact(Context.MainApplication, gesture, out binding))
        {
            return true;
        }

        return TryGetExact(context.Value, gesture, out binding);
    }

    public bool TryResolve(Context context, Gesture gesture, out KeyBind? binding) =>
        TryResolve(new KeyboardContext(context), gesture, out binding);

    public bool TryGetExact(Context context, Gesture gesture, out KeyBind? binding)
    {
        if (_byContextAndGesture.TryGetValue((context, gesture), out KeyBind[]? matches) && matches.Length > 0)
        {
            binding = matches[0];
            return true;
        }

        binding = null;
        return false;
    }

    public IReadOnlyList<KeyBind> GetBindings(ActionId actionId) =>
        _byAction.TryGetValue(actionId, out KeyBind[]? bindings)
            ? bindings
            : Array.Empty<KeyBind>();

    public IReadOnlyList<Gesture> GetConfiguredGestures(ActionId actionId) =>
        GetBindings(actionId)
            .Select(binding => binding.Gesture)
            .Distinct()
            .OrderBy(GestureParser.Format, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Returns only gestures that resolve to this action in the supplied
    /// context. Conflicting or globally-shadowed bindings are not presented
    /// as shortcuts for an action they would not invoke.
    /// </summary>
    public IReadOnlyList<Gesture> GetEffectiveGestures(
        ActionId actionId,
        KeyboardContext context) =>
        GetBindings(actionId)
            .Select(binding => binding.Gesture)
            .Distinct()
            .Where(gesture =>
                TryResolve(context, gesture, out KeyBind? resolved) &&
                resolved?.ActionId == actionId)
            .OrderBy(GestureParser.Format, StringComparer.Ordinal)
            .ToArray();

    public IReadOnlyList<Gesture> GetEffectiveGestures(ActionId actionId, Context context) =>
        GetEffectiveGestures(actionId, new KeyboardContext(context));

    public IReadOnlyList<BindingConflict> GetConflicts()
    {
        var conflicts = new List<BindingConflict>();

        foreach (var pair in _byContextAndGesture)
        {
            if (pair.Value.Select(binding => binding.TargetKey).Distinct(StringComparer.Ordinal).Count() <= 1)
                continue;

            conflicts.Add(new BindingConflict(
                pair.Key.Gesture,
                [pair.Key.Context],
                pair.Value,
                pair.Value[0]));
        }

        foreach (var globalGroup in _byContextAndGesture
            .Where(pair => pair.Key.Context == Context.MainApplication))
        {
            KeyBind globalWinner = globalGroup.Value[0];
            foreach (IGrouping<Context, KeyBind> localGroup in Bindings
                .Where(binding => binding.Context != Context.MainApplication &&
                    binding.Gesture == globalGroup.Key.Gesture &&
                    binding.TargetKey != globalWinner.TargetKey)
                .GroupBy(binding => binding.Context))
            {
                KeyBind[] participants = [.. globalGroup.Value, .. localGroup
                    .OrderBy(binding => binding.TargetKey, StringComparer.Ordinal)];
                conflicts.Add(new BindingConflict(
                    globalGroup.Key.Gesture,
                    [Context.MainApplication, localGroup.Key],
                    participants,
                    globalWinner));
            }
        }

        return conflicts;
    }

    internal Map WithBindings(IEnumerable<KeyBind> bindings) => new(bindings);
}

/// <summary>A detected same-context collision or global/local shadowing pair.</summary>
public sealed record BindingConflict(
    Gesture Gesture,
    IReadOnlyList<Context> Contexts,
    IReadOnlyList<KeyBind> Bindings,
    KeyBind WinningBinding);
