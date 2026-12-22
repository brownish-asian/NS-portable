using System;

namespace navigationshurely.keyboard;

/// <summary>
/// A context-specific association between a physical gesture and an action.
/// A binding can instead consume a gesture without invoking an action.
/// </summary>
public sealed record KeyBind
{
    public Context Context { get; }
    public Gesture Gesture { get; }
    public ActionId? ActionId { get; }
    public bool ConsumeInputWithoutAction { get; }

    public KeyBind(Context context, Gesture gesture, ActionId actionId)
        : this(context, gesture, actionId, consumeInputWithoutAction: false)
    {
    }

    private KeyBind(Context context, Gesture gesture, ActionId? actionId, bool consumeInputWithoutAction)
    {
        if (!Enum.IsDefined(typeof(Context), context))
            throw new ArgumentOutOfRangeException(nameof(context));
        if (!Gesture.TryCreate(gesture.Key, gesture.Modifiers, out _))
            throw new ArgumentOutOfRangeException(nameof(gesture));
        if (actionId.HasValue && string.IsNullOrWhiteSpace(actionId.Value.Value))
            throw new ArgumentException("A key binding action needs a valid identifier.", nameof(actionId));
        if (actionId.HasValue == consumeInputWithoutAction)
            throw new ArgumentException("A key binding must target exactly one action or consume input without an action.");

        Context = context;
        Gesture = gesture;
        ActionId = actionId;
        ConsumeInputWithoutAction = consumeInputWithoutAction;
    }

    public static KeyBind Consume(Context context, Gesture gesture) =>
        new(context, gesture, actionId: null, consumeInputWithoutAction: true);

    public string TargetKey => ActionId?.Value ?? "~consume";
}
