using System;

namespace navigationshurely.keyboard;

/// <summary>
/// Parser/UI contexts used to resolve one physical keypress. Pending parser
/// states are separate contexts; no timed multi-key sequence engine is needed.
/// </summary>
public enum Context
{
    MainBookStart,
    MainBookAlias,
    MainChapterStart,
    MainChapterQuantifier,
    MainVerseStart,
    MainVerseQuantifier,
    MainSemicolonStart,
    MainSemicolonAlias,
    MainSemicolonCopyPending,
    MainSemicolonMarkPending,
    MainMarkTeleportPending,

    SearchQuery,
    SearchFilterStart,
    SearchFilterBook,
    SearchFilterQuantifier,
    SearchFilterDecision,
    SearchFilterTestamentDecision,
    SearchFilterLanguageDecision,
    SearchFilterOrderDecision,
    SearchFilterMatchCaseDecision,
    SearchChoiceStart,
    SearchChoiceQuantifier,
    SearchChoicePrefixPending,
    SearchAbsolutePath,

    MainApplication,
    HelpWindow,
    HelpWindowSecondG,
    FreeMove
}

/// <summary>
/// Identifies the currently active context and whether main-window application
/// shortcuts participate in lookup. Help and FreeMove have their own shortcut
/// domains, matching the existing window routing.
/// </summary>
public readonly record struct KeyboardContext
{
    public Context Value { get; }
    public bool IncludeMainApplicationBindings { get; }

    public KeyboardContext(Context value)
        : this(value, value is not (Context.HelpWindow or Context.HelpWindowSecondG or Context.FreeMove), validate: true)
    {
    }

    public KeyboardContext(Context value, bool includeMainApplicationBindings)
        : this(value, includeMainApplicationBindings, validate: true)
    {
    }

    private KeyboardContext(Context value, bool includeMainApplicationBindings, bool validate)
    {
        if (validate && !Enum.IsDefined(value))
            throw new ArgumentOutOfRangeException(nameof(value));

        Value = value;
        IncludeMainApplicationBindings = includeMainApplicationBindings;
    }

    /// <summary>
    /// Creates a context from the app's own parser state. The parser returns
    /// defined Context values, so repeating the public-boundary enum check for
    /// every physical keypress is unnecessary.
    /// </summary>
    internal static KeyboardContext FromTrustedContext(Context value) =>
        new(
            value,
            value is not (Context.HelpWindow or Context.HelpWindowSecondG or Context.FreeMove),
            validate: false);

    public static implicit operator KeyboardContext(Context context) => new(context);
}
