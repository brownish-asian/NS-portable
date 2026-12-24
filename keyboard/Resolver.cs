using System;
using Avalonia.Input;

namespace navigationshurely.keyboard;

public enum ResolutionKind
{
    MatchedAction,
    UnhandledInput,
    Consumed
}

/// <summary>The structured outcome of resolving one physical keypress.</summary>
public readonly record struct ResolutionResult(
    ResolutionKind Kind,
    Gesture? Gesture = null,
    ActionId? ActionId = null,
    KeyBind? Binding = null)
{
    public bool HasAction => Kind == ResolutionKind.MatchedAction && ActionId.HasValue;
}

/// <summary>
/// Resolves Avalonia key events to semantic actions without converting them
/// into characters or modifying the current input pipeline.
/// </summary>
public sealed class Resolver
{
    public ResolutionResult Resolve(
        KeyEventArgs input,
        KeyboardContext context,
        Map activeMap)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(activeMap);

        if (!Gesture.TryCreate(input.Key, input.KeyModifiers, out Gesture gesture))
            return new ResolutionResult(ResolutionKind.Consumed);

        // This event-boundary path has already validated the physical key and
        // modifiers. Resolve it directly rather than repeating that validation.
        return ResolveValidatedGesture(gesture, context, activeMap);
    }

    public ResolutionResult Resolve(
        Gesture gesture,
        KeyboardContext context,
        Map activeMap)
    {
        ArgumentNullException.ThrowIfNull(activeMap);

        if (!Gesture.TryCreate(gesture.Key, gesture.Modifiers, out Gesture validatedGesture))
            return new ResolutionResult(ResolutionKind.Consumed);

        return ResolveValidatedGesture(validatedGesture, context, activeMap);
    }

    private static ResolutionResult ResolveValidatedGesture(
        Gesture gesture,
        KeyboardContext context,
        Map activeMap)
    {
        if (!activeMap.TryResolve(context, gesture, out KeyBind? binding) || binding is null)
        {
            // FreeMove owns and swallows every key that is not one of its
            // explicit shortcuts. Other contexts leave ordinary/unbound input
            // to their existing owner.
            return context.Value == Context.FreeMove
                ? new ResolutionResult(ResolutionKind.Consumed, gesture)
                : new ResolutionResult(ResolutionKind.UnhandledInput, gesture);
        }

        if (binding.ConsumeInputWithoutAction)
            return new ResolutionResult(ResolutionKind.Consumed, gesture, Binding: binding);

        return new ResolutionResult(
            ResolutionKind.MatchedAction,
            gesture,
            binding.ActionId,
            binding);
    }

    public ResolutionResult Resolve(
        KeyEventArgs input,
        Context context,
        Map activeMap) =>
        Resolve(input, new KeyboardContext(context), activeMap);

    public ResolutionResult Resolve(
        Gesture gesture,
        Context context,
        Map activeMap) =>
        Resolve(gesture, new KeyboardContext(context), activeMap);
}
