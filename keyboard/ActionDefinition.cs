using System;
using System.Collections.Generic;
using System.Linq;

namespace navigationshurely.keyboard;

public enum ActionCategory
{
    Application,
    NavigationMode,
    Movement,
    Quantifier,
    Marks,
    History,
    Translation,
    Interface,
    Clipboard,
    Search,
    SearchFilter,
    Help,
    Background
}

/// <summary>A factory-default gesture in one particular parser/UI context.</summary>
public sealed record DefaultKeyBinding(Context Context, Gesture Gesture);

/// <summary>Metadata for one semantic action, independent of its physical keys.</summary>
public sealed class ActionDefinition
{
    public ActionId Id { get; }
    public string Name { get; }
    public IReadOnlySet<Context> Contexts { get; }
    public IReadOnlyList<Gesture> FactoryDefaultGestures { get; }
    public Gesture? FactoryDefaultGesture => FactoryDefaultGestures.Count == 0
        ? null
        : FactoryDefaultGestures[0];
    public IReadOnlyList<DefaultKeyBinding> FactoryDefaultBindings { get; }
    public ActionCategory Category { get; }
    public bool IsApplicationLevel { get; }
    public bool IsLinguistAction => !IsApplicationLevel;

    public ActionDefinition(
        ActionId id,
        string name,
        IEnumerable<Context> contexts,
        IEnumerable<DefaultKeyBinding> factoryDefaultBindings,
        ActionCategory category,
        bool isApplicationLevel)
    {
        if (string.IsNullOrWhiteSpace(id.Value))
            throw new ArgumentException("An action needs a stable identifier.", nameof(id));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("An action needs a human-readable name.", nameof(name));
        if (!Enum.IsDefined(typeof(ActionCategory), category))
            throw new ArgumentOutOfRangeException(nameof(category));

        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(factoryDefaultBindings);

        Context[] contextArray = contexts.Distinct().ToArray();
        DefaultKeyBinding[] bindingArray = factoryDefaultBindings.Distinct().ToArray();

        if (contextArray.Length == 0)
            throw new ArgumentException("An action must declare at least one context.", nameof(contexts));

        if (contextArray.Any(context => !Enum.IsDefined(typeof(Context), context)))
            throw new ArgumentException("An action contains an unknown context.", nameof(contexts));

        if (bindingArray.Any(binding => binding is null ||
            !contextArray.Contains(binding.Context) ||
            !Gesture.TryCreate(binding.Gesture.Key, binding.Gesture.Modifiers, out _)))
        {
            throw new ArgumentException(
                "Every default binding must use a valid gesture in one of the action's declared contexts.",
                nameof(factoryDefaultBindings));
        }

        Id = id;
        Name = name.Trim();
        Contexts = new HashSet<Context>(contextArray);
        FactoryDefaultBindings = bindingArray;
        FactoryDefaultGestures = bindingArray.Select(binding => binding.Gesture).Distinct().ToArray();
        Category = category;
        IsApplicationLevel = isApplicationLevel;
    }
}
