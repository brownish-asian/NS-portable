using System;
using System.Collections.Generic;
using System.Linq;

namespace navigationshurely.keyboard;

/// <summary>
/// The authoritative list of semantic actions and their factory-default
/// physical gestures. The definitions mirror the current Linguist, MainWindow,
/// HelpWindow and FreeMove keyboard routes without wiring into those routes.
/// </summary>
public sealed class ActionCatalog
{
    private readonly Dictionary<ActionId, ActionDefinition> _definitions;
    private readonly IReadOnlyList<KeyValuePair<char, int>> _movementQuantifierOptions;
    private readonly IReadOnlyList<KeyValuePair<char, int>> _movementQuantifierOptionsWithFast;
    private readonly IReadOnlyList<(ActionId ActionId, int Quantity, bool IsFastQuantifier)> _movementQuantifierActions;
    private readonly IReadOnlyList<(ActionId ActionId, int Quantity, bool IsFastQuantifier)> _movementQuantifierActionsWithFast;

    private static readonly KeyValuePair<char, int>[] RegularQuantifierKeys =
    [
        new('z', 0), new('u', 1), new('d', 2), new('t', 3), new('a', 4),
        new('i', 5), new('s', 6), new('e', 7), new('o', 8), new('n', 9)
    ];

    private static readonly (char Key, int Quantity, string Gesture)[] FastQuantifierKeys =
    [
        ('h', 10, "H"), ('l', 11, "L"), ('w', 12, "W"), ('y', 13, "Y"),
        ('p', 14, "P"), ('m', 15, "M"), ('q', 20, "Q"), ('x', 100, "X"),
        ('U', 111, "Shift+U"), ('D', 22, "Shift+D"), ('T', 33, "Shift+T"),
        ('A', 44, "Shift+A"), ('I', 55, "Shift+I"), ('S', 66, "Shift+S"),
        ('E', 77, "Shift+E"), ('O', 88, "Shift+O"), ('N', 99, "Shift+N")
    ];

    public static ActionCatalog Default { get; } = CreateDefault();

    public IReadOnlyCollection<ActionDefinition> Definitions => _definitions.Values;

    public ActionCatalog(IEnumerable<ActionDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        _definitions = new Dictionary<ActionId, ActionDefinition>();

        foreach (ActionDefinition? definition in definitions)
        {
            if (definition is null)
                throw new ArgumentException("The action catalog cannot contain a null definition.", nameof(definitions));

            if (!_definitions.TryAdd(definition.Id, definition))
                throw new ArgumentException($"Duplicate action identifier '{definition.Id}'.", nameof(definitions));
        }

        // These lists describe the immutable action catalogue, not the current
        // navigation state. Build the two variants once rather than enumerating,
        // sorting and allocating them whenever the hints panel is refreshed.
        _movementQuantifierOptions = Array.AsReadOnly(BuildMovementQuantifierOptions(includeFast: false));
        _movementQuantifierOptionsWithFast = Array.AsReadOnly(BuildMovementQuantifierOptions(includeFast: true));
        _movementQuantifierActions = Array.AsReadOnly(BuildMovementQuantifierActions(includeFast: false));
        _movementQuantifierActionsWithFast = Array.AsReadOnly(BuildMovementQuantifierActions(includeFast: true));
    }

    public bool TryGet(ActionId id, out ActionDefinition? definition) =>
        _definitions.TryGetValue(id, out definition);

    public ActionDefinition? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        return _definitions.TryGetValue(new ActionId(id), out ActionDefinition? definition)
            ? definition
            : null;
    }

    public ActionDefinition GetRequired(ActionId id) =>
        _definitions.TryGetValue(id, out ActionDefinition? definition)
            ? definition
            : throw new KeyNotFoundException($"Unknown keyboard action '{id}'.");

    public IReadOnlyList<ActionDefinition> ForContext(Context context) =>
        _definitions.Values
            .Where(definition => definition.Contexts.Contains(context))
            .OrderBy(definition => definition.Id.Value, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Returns the legacy quantifier choices for the navigation suggestion
    /// list. Their aliases and values live here alongside the semantic action
    /// definitions, rather than in Linguist's character parser.
    /// </summary>
    public IReadOnlyList<KeyValuePair<char, int>> GetMovementQuantifierOptions(bool includeFast) =>
        includeFast ? _movementQuantifierOptionsWithFast : _movementQuantifierOptions;

    private static KeyValuePair<char, int>[] BuildMovementQuantifierOptions(bool includeFast)
    {
        IEnumerable<KeyValuePair<char, int>> options = includeFast
            ? RegularQuantifierKeys.Where(pair => pair.Value > 0)
                .Concat(FastQuantifierKeys.Select(pair =>
                    new KeyValuePair<char, int>(pair.Key, pair.Quantity)))
            : RegularQuantifierKeys;

        return options.OrderBy(pair => pair.Value).ToArray();
    }

    /// <summary>
    /// Returns the semantic movement-quantity actions used by the navigation
    /// suggestion list. Physical gestures are supplied by the active Map,
    /// rather than by the parser's legacy character aliases.
    /// </summary>
    public IReadOnlyList<(ActionId ActionId, int Quantity, bool IsFastQuantifier)>
        GetMovementQuantifierActions(bool includeFast) =>
            includeFast ? _movementQuantifierActionsWithFast : _movementQuantifierActions;

    private (ActionId ActionId, int Quantity, bool IsFastQuantifier)[]
        BuildMovementQuantifierActions(bool includeFast)
    {
        var options = new List<(ActionId ActionId, int Quantity, bool IsFastQuantifier)>();

        foreach (ActionDefinition definition in _definitions.Values)
        {
            if (!ActionIds.TryGetQuantifierValue(
                    definition.Id,
                    out int quantity,
                    out bool isFastQuantifier))
            {
                continue;
            }

            if (isFastQuantifier && !includeFast)
                continue;

            // Match the existing suggestion ordering: when fast quantities
            // are available, regular zero is omitted and every other quantity
            // remains in ascending numeric order.
            if (includeFast && !isFastQuantifier && quantity == 0)
                continue;

            options.Add((definition.Id, quantity, isFastQuantifier));
        }

        return options.OrderBy(option => option.Quantity).ToArray();
    }

    public bool TryGetRegularQuantifierValue(char alias, out int value)
    {
        foreach (KeyValuePair<char, int> pair in RegularQuantifierKeys)
        {
            if (pair.Key == alias)
            {
                value = pair.Value;
                return true;
            }
        }

        value = 0;
        return false;
    }

    public bool TryGetFastQuantifierValue(char alias, out int value)
    {
        foreach (var fastQuantifier in FastQuantifierKeys)
        {
            if (fastQuantifier.Key == alias)
            {
                value = fastQuantifier.Quantity;
                return true;
            }
        }

        value = 0;
        return false;
    }

    public static ActionCatalog CreateDefault()
    {
        var definitions = new List<ActionDefinition>();

        Gesture G(string specification) => GestureParser.Parse(specification);
        void Add(
            string id,
            string name,
            ActionCategory category,
            bool applicationLevel,
            IEnumerable<Context> contexts,
            params string[] gestures)
        {
            Context[] contextArray = contexts.Distinct().ToArray();
            Gesture[] gestureArray = gestures.Select(G).Distinct().ToArray();
            var defaults = contextArray
                .SelectMany(context => gestureArray.Select(gesture => new DefaultKeyBinding(context, gesture)))
                .ToArray();

            definitions.Add(new ActionDefinition(
                new ActionId(id), name, contextArray, defaults, category, applicationLevel));
        }

        void AddPerContext(
            string id,
            string name,
            ActionCategory category,
            bool applicationLevel,
            IEnumerable<Context> contexts,
            IEnumerable<DefaultKeyBinding> defaults)
        {
            definitions.Add(new ActionDefinition(
                new ActionId(id), name, contexts, defaults, category, applicationLevel));
        }

        Context[] mainContexts =
        [
            Context.MainBookStart,
            Context.MainBookAlias,
            Context.MainChapterStart,
            Context.MainChapterQuantifier,
            Context.MainVerseStart,
            Context.MainVerseQuantifier,
            Context.MainSemicolonStart,
            Context.MainSemicolonAlias,
            Context.MainSemicolonCopyPending,
            Context.MainSemicolonMarkPending,
            Context.MainMarkTeleportPending
        ];

        Context[] searchContexts =
        [
            Context.SearchQuery,
            Context.SearchFilterStart,
            Context.SearchFilterBook,
            Context.SearchFilterQuantifier,
            Context.SearchFilterDecision,
            Context.SearchFilterTestamentDecision,
            Context.SearchFilterLanguageDecision,
            Context.SearchFilterOrderDecision,
            Context.SearchFilterMatchCaseDecision,
            Context.SearchChoiceStart,
            Context.SearchChoiceQuantifier,
            Context.SearchChoicePrefixPending,
            Context.SearchAbsolutePath
        ];

        Context[] mainModeStartContexts =
        [
            Context.MainBookStart,
            Context.MainChapterStart,
            Context.MainVerseStart,
            Context.MainSemicolonStart
        ];

        Context[] movementStartContexts =
        [Context.MainChapterStart, Context.MainVerseStart, Context.SearchChoiceStart];
        Context[] movementQuantifierContexts =
        [Context.MainChapterQuantifier, Context.MainVerseQuantifier, Context.SearchChoiceQuantifier];
        Context[] searchChoiceContexts =
        [Context.SearchChoiceStart, Context.SearchChoiceQuantifier];
        Context[] searchSubmitContexts =
        [
            Context.SearchQuery,
            Context.SearchFilterStart,
            Context.SearchFilterBook,
            Context.SearchFilterQuantifier,
            Context.SearchFilterDecision,
            Context.SearchFilterTestamentDecision,
            Context.SearchFilterLanguageDecision,
            Context.SearchFilterOrderDecision,
            Context.SearchFilterMatchCaseDecision
        ];
        Context[] helpContexts = [Context.HelpWindow, Context.HelpWindowSecondG];

        // Navigation hints are only relevant in the four normal navigation
        // modes. Keeping this binding out of MainApplication lets '?' remain
        // ordinary text in every Search context.
        Add(ActionIds.ToggleHints, "Toggle navigation hints", ActionCategory.Application, false,
            [
                Context.MainBookStart,
                Context.MainBookAlias,
                Context.MainChapterStart,
                Context.MainChapterQuantifier,
                Context.MainVerseStart,
                Context.MainVerseQuantifier,
                Context.MainSemicolonStart,
                Context.MainSemicolonAlias,
                Context.MainSemicolonCopyPending,
                Context.MainSemicolonMarkPending,
                Context.MainMarkTeleportPending
            ], "Shift+OemQuestion");
        Add(ActionIds.OpenTerminal, "Open the admin terminal", ActionCategory.Application, true,
            [Context.MainApplication], "Ctrl+T");
        Add(ActionIds.VerseFontRefit, "Refit the current verse text", ActionCategory.Application, true,
            [Context.MainApplication], "Ctrl+R");
        Add(ActionIds.VerseFontDecrease, "Decrease verse text size", ActionCategory.Application, true,
            [Context.MainApplication], "Ctrl+OemComma");
        Add(ActionIds.VerseFontIncrease, "Increase verse text size", ActionCategory.Application, true,
            [Context.MainApplication], "Ctrl+OemPeriod");
        Add(ActionIds.Quit, "Quit the application", ActionCategory.Application, true,
            [Context.MainApplication, Context.HelpWindow, Context.HelpWindowSecondG, Context.FreeMove], "Ctrl+Q");
        Add(ActionIds.ExitFreeMove, "Exit FreeMove", ActionCategory.Application, true,
            [Context.FreeMove], "Escape");

        // Main navigation mode switches are only active at a parser start.
        Add(ActionIds.ModeBook, "Switch to Book mode", ActionCategory.NavigationMode, false,
            [Context.MainChapterStart, Context.MainVerseStart, Context.MainSemicolonStart], "B");
        Add(ActionIds.ModeChapter, "Switch to Chapter mode", ActionCategory.NavigationMode, false,
            mainModeStartContexts, "C");
        Add(ActionIds.ModeVerse, "Switch to Verse mode", ActionCategory.NavigationMode, false,
            mainModeStartContexts, "V");
        Add(ActionIds.ModeSemicolon, "Switch to Semicolon mode", ActionCategory.NavigationMode, false,
            mainModeStartContexts, "OemSemicolon");
        Add(ActionIds.ModeSearch, "Enter Search mode", ActionCategory.NavigationMode, false,
            mainModeStartContexts, "OemQuestion");

        // Directional movement and absolute result-list positioning.
        Add(ActionIds.MoveDown, "Move down one item", ActionCategory.Movement, false,
            [Context.MainBookStart, .. movementStartContexts, .. movementQuantifierContexts], "J");
        Add(ActionIds.MoveUp, "Move up one item", ActionCategory.Movement, false,
            [Context.MainBookStart, .. movementStartContexts, .. movementQuantifierContexts], "K");
        Add(ActionIds.RepeatPreviousMovement, "Repeat the previous movement quantity", ActionCategory.Movement, false,
            movementStartContexts, "OemPeriod");
        Add(ActionIds.MoveAbsolute, "Complete movement at the current quantity", ActionCategory.Movement, false,
            [Context.MainChapterQuantifier, Context.MainVerseQuantifier], "Space");
        Add(ActionIds.MoveAbsoluteTop, "Move to the first search result", ActionCategory.Movement, false,
            [Context.SearchChoicePrefixPending], "G");
        Add(ActionIds.MoveAbsoluteBottom, "Move to the last search result", ActionCategory.Movement, false,
            searchChoiceContexts, "Shift+G");

        // Standard quantity aliases and their number-row equivalents. The
        // Search Choice start context reserves i for absolute-path filtering,
        // so only the physical 5 key is bound there for the value five.
        Context[] quantityContexts =
        [
            Context.MainChapterStart,
            Context.MainChapterQuantifier,
            Context.MainVerseStart,
            Context.MainVerseQuantifier,
            Context.SearchChoiceStart,
            Context.SearchChoiceQuantifier,
            Context.SearchFilterQuantifier
        ];

        for (int value = 0; value <= 9; value++)
        {
            char alias = RegularQuantifierKeys[value].Key;
            string id = ActionIds.Quantifier(value).Value;
            string name = $"Enter movement quantity digit {value}";
            var defaults = new List<DefaultKeyBinding>();
            foreach (Context context in quantityContexts)
            {
                bool aliasAllowed = !(value == 5 &&
                    (context is Context.SearchChoiceStart or Context.SearchChoiceQuantifier));
                if (aliasAllowed)
                    defaults.Add(new DefaultKeyBinding(context, G(alias.ToString().ToUpperInvariant())));

                defaults.Add(new DefaultKeyBinding(context, G(value.ToString())));

                // Search's original character parser also accepted numpad
                // digits. Keep those as physical semantic bindings in Search
                // quantifier contexts without changing Stage 2 main bindings.
                if (context is Context.SearchChoiceStart or
                    Context.SearchChoiceQuantifier or Context.SearchFilterQuantifier)
                {
                    defaults.Add(new DefaultKeyBinding(context, G($"NumPad{value}")));
                    // InputHandler historically ignores Shift for numpad
                    // digits, so preserve that accepted combination too.
                    defaults.Add(new DefaultKeyBinding(context, G($"Shift+NumPad{value}")));
                }
            }

            AddPerContext(id, name, ActionCategory.Quantifier, false, quantityContexts, defaults);
        }

        // Fast quantifiers are only recognised at the beginning of Chapter,
        // Verse and normal Search Choice movement commands.
        foreach ((char _, int quantity, string key) in FastQuantifierKeys)
        {
            Add(ActionIds.FastQuantifier(quantity).Value, $"Fast movement quantity {quantity}",
                ActionCategory.Quantifier, false, movementStartContexts, key);
        }

        // Marks, history, translation, UI, help, backgrounds and interface.
        Add(ActionIds.MarkSetPrefix, "Begin setting a mark", ActionCategory.Marks, false,
            [Context.MainSemicolonStart], "Q");
        Add(ActionIds.MarkTeleportPrefix, "Begin teleporting to a mark", ActionCategory.Marks, false,
            mainContexts.Where(context => context != Context.MainMarkTeleportPending), "OemQuotes");
        Add(ActionIds.HistoryPrevious, "Navigate to the previous history entry", ActionCategory.History, false,
            [Context.MainSemicolonStart], "R");
        Add(ActionIds.HistoryNext, "Navigate to the next history entry", ActionCategory.History, false,
            [Context.MainSemicolonStart], "Z");
        Add(ActionIds.TranslationToggle, "Change Bible translation", ActionCategory.Translation, false,
            [Context.MainSemicolonStart], "X");
        Add(ActionIds.UiToggle, "Toggle application interface visibility", ActionCategory.Interface, false,
            [Context.MainSemicolonStart], "E");
        Add(ActionIds.HelpOpen, "Open the help window", ActionCategory.Help, false,
            [Context.MainSemicolonStart], "F");
        Add(ActionIds.BackgroundNext, "Cycle to the next background", ActionCategory.Background, false,
            [Context.MainSemicolonStart], "Tab");
        Add(ActionIds.BackgroundPrevious, "Cycle to the previous background", ActionCategory.Background, false,
            [Context.MainSemicolonStart], "Shift+Tab");
        Add(ActionIds.InterfaceToggle, "Switch application interface", ActionCategory.Interface, false,
            [Context.MainSemicolonStart], "0");

        Add(ActionIds.ClipboardPrefix, "Begin a clipboard command", ActionCategory.Clipboard, false,
            [Context.MainSemicolonStart], "Y");
        Add(ActionIds.ClipboardCopyAll, "Copy the current verse and title", ActionCategory.Clipboard, false,
            [Context.MainSemicolonCopyPending], "Y");
        Add(ActionIds.ClipboardCopyTitle, "Copy the current title", ActionCategory.Clipboard, false,
            [Context.MainSemicolonCopyPending], "F");
        Add(ActionIds.ClipboardCopyVerse, "Copy the current verse", ActionCategory.Clipboard, false,
            [Context.MainSemicolonCopyPending], "V");

        Add(ActionIds.InputBackspace, "Delete the previous input character", ActionCategory.NavigationMode, false,
            [Context.MainBookAlias, Context.MainSemicolonAlias, Context.MainSemicolonCopyPending], "Backspace");
        Add(ActionIds.InputDeletePreviousWord, "Delete the unfinished alias", ActionCategory.NavigationMode, false,
            [Context.MainBookAlias, Context.MainSemicolonAlias, Context.MainSemicolonCopyPending], "Ctrl+Backspace");

        // Search state transitions and Query editing.
        Add(ActionIds.SearchExit, "Exit Search mode", ActionCategory.Search, false,
            searchContexts, "OemQuestion");
        Add(ActionIds.SearchNextState, "Move to the next Search view", ActionCategory.Search, false,
            searchContexts, "Tab");
        Add(ActionIds.SearchPreviousState, "Move to the previous Search view", ActionCategory.Search, false,
            searchContexts, "Shift+Tab");
        // Enter is handled before the Filter parser's sub-state switch. Keep
        // it resolvable in every Filter sub-context so the parser can preserve
        // its existing incomplete-filter response rather than treating Enter
        // as an invalid filter value.
        Add(ActionIds.SearchSubmit, "Submit the current search", ActionCategory.Search, false,
            searchSubmitContexts, "Enter");
        Add(ActionIds.SearchQueryBackspace, "Delete the previous search character", ActionCategory.Search, false,
            [Context.SearchQuery], "Backspace");
        Add(ActionIds.SearchQueryDeletePreviousWord, "Delete the previous search word", ActionCategory.Search, false,
            [Context.SearchQuery], "Ctrl+Backspace");

        // Filter selector keys are separate semantic actions; text entered
        // after a selector remains ordinary input for the active parser context.
        Add(ActionIds.SearchFilterSelectBook, "Select the Book search filter", ActionCategory.SearchFilter, false,
            [Context.SearchFilterStart], "B");
        Add(ActionIds.SearchFilterSelectChapter, "Select the Chapter search filter", ActionCategory.SearchFilter, false,
            [Context.SearchFilterStart], "C");
        Add(ActionIds.SearchFilterSelectVerse, "Select the Verse search filter", ActionCategory.SearchFilter, false,
            [Context.SearchFilterStart], "V");
        Add(ActionIds.SearchFilterSelectTestament, "Select the Testament search filter", ActionCategory.SearchFilter, false,
            [Context.SearchFilterStart], "T");
        Add(ActionIds.SearchFilterSelectLanguage, "Select the Language search filter", ActionCategory.SearchFilter, false,
            [Context.SearchFilterStart], "L");
        Add(ActionIds.SearchFilterSelectOrder, "Select the Order search filter", ActionCategory.SearchFilter, false,
            [Context.SearchFilterStart], "O");
        Add(ActionIds.SearchFilterSelectMatchCase, "Select the Match-case search filter", ActionCategory.SearchFilter, false,
            [Context.SearchFilterStart], "M");

        Add(ActionIds.SearchFilterRemoveBook, "Remove the Book search filter", ActionCategory.SearchFilter, false,
            [Context.SearchFilterBook], "Space");
        Add(ActionIds.SearchFilterFinishQuantifier, "Finish or remove a numeric search filter", ActionCategory.SearchFilter, false,
            [Context.SearchFilterQuantifier], "Space");
        Add(ActionIds.SearchFilterFinishQuantifierDown, "Finish a search quantity with downward movement", ActionCategory.SearchFilter, false,
            [Context.SearchFilterQuantifier], "J");
        Add(ActionIds.SearchFilterFinishQuantifierUp, "Finish a search quantity with upward movement", ActionCategory.SearchFilter, false,
            [Context.SearchFilterQuantifier], "K");

        Add(ActionIds.SearchFilterTestamentOld, "Choose the Old Testament filter option", ActionCategory.SearchFilter, false,
            [Context.SearchFilterTestamentDecision], "O");
        Add(ActionIds.SearchFilterTestamentNew, "Choose the New Testament filter option", ActionCategory.SearchFilter, false,
            [Context.SearchFilterTestamentDecision], "N");
        Add(ActionIds.SearchFilterTestamentRemove, "Remove the Testament filter", ActionCategory.SearchFilter, false,
            [Context.SearchFilterTestamentDecision], "Space");
        Add(ActionIds.SearchFilterLanguageEnglish, "Choose English search results", ActionCategory.SearchFilter, false,
            [Context.SearchFilterLanguageDecision], "E");
        Add(ActionIds.SearchFilterLanguageTagalog, "Choose Tagalog search results", ActionCategory.SearchFilter, false,
            [Context.SearchFilterLanguageDecision], "T");
        Add(ActionIds.SearchFilterLanguageCurrent, "Use the current Bible translation", ActionCategory.SearchFilter, false,
            [Context.SearchFilterLanguageDecision], "C");
        Add(ActionIds.SearchFilterOrderAny, "Choose any-order search matching", ActionCategory.SearchFilter, false,
            [Context.SearchFilterOrderDecision], "A");
        Add(ActionIds.SearchFilterOrderStrict, "Choose strict-order search matching", ActionCategory.SearchFilter, false,
            [Context.SearchFilterOrderDecision], "S");
        Add(ActionIds.SearchFilterMatchCaseFalse, "Disable search case matching", ActionCategory.SearchFilter, false,
            [Context.SearchFilterMatchCaseDecision], "F");
        Add(ActionIds.SearchFilterMatchCaseTrue, "Enable search case matching", ActionCategory.SearchFilter, false,
            [Context.SearchFilterMatchCaseDecision], "T");

        // Choice mode navigation and the separate absolute-path submode.
        Add(ActionIds.SearchChoiceSelectResult, "Navigate to the selected search result", ActionCategory.Search, false,
            searchChoiceContexts, "Enter");
        Add(ActionIds.SearchChoiceMoveDown20, "Move down twenty search results", ActionCategory.Movement, false,
            searchChoiceContexts, "Ctrl+D");
        Add(ActionIds.SearchChoiceMoveUp20, "Move up twenty search results", ActionCategory.Movement, false,
            searchChoiceContexts, "Ctrl+U");
        Add(ActionIds.SearchChoiceMoveDown40, "Move down forty search results", ActionCategory.Movement, false,
            searchChoiceContexts, "Ctrl+F");
        Add(ActionIds.SearchChoiceMoveUp40, "Move up forty search results", ActionCategory.Movement, false,
            searchChoiceContexts, "Ctrl+B");
        Add(ActionIds.SearchChoiceGoTopPrefix, "Begin the two-key go-to-top command", ActionCategory.Movement, false,
            searchChoiceContexts, "G");
        Add(ActionIds.SearchChoiceAbsolutePathRetain, "Enter absolute-path filtering and retain its text", ActionCategory.Search, false,
            searchChoiceContexts, "I");
        Add(ActionIds.SearchChoiceAbsolutePathClear, "Enter absolute-path filtering and clear its text", ActionCategory.Search, false,
            searchChoiceContexts, "C");
        Add(ActionIds.SearchChoiceAbsolutePathExit, "Leave absolute-path filtering", ActionCategory.Search, false,
            [Context.SearchAbsolutePath], "Escape");
        Add(ActionIds.SearchChoiceAbsolutePathBackspace, "Delete one absolute-path character", ActionCategory.Search, false,
            [Context.SearchAbsolutePath], "Backspace");
        Add(ActionIds.SearchChoiceAbsolutePathDeletePreviousWord, "Delete the previous absolute-path word", ActionCategory.Search, false,
            [Context.SearchAbsolutePath], "Ctrl+Backspace");

        // In normal Choice mode Escape is an intentional no-op. It remains a
        // semantic action so Linguist can preserve the parser's existing
        // incomplete-command feedback. In Absolute Path mode it exits that
        // submode through the separate action above.
        Add(ActionIds.SearchChoiceEscapeNoOp, "Keep normal Search Choice mode active", ActionCategory.Search, false,
            searchChoiceContexts, "Escape");

        // HelpWindow has its own key route and a pending second-G context.
        Add(ActionIds.HelpScrollDown, "Scroll the help document down", ActionCategory.Help, true,
            helpContexts, "J", "Down");
        Add(ActionIds.HelpScrollUp, "Scroll the help document up", ActionCategory.Help, true,
            helpContexts, "K", "Up");
        Add(ActionIds.HelpPageUpHalf, "Scroll half a page up in Help", ActionCategory.Help, true,
            helpContexts, "Ctrl+U");
        Add(ActionIds.HelpPageDownHalf, "Scroll half a page down in Help", ActionCategory.Help, true,
            helpContexts, "Ctrl+D");
        Add(ActionIds.HelpPageDownFull, "Scroll one page down in Help", ActionCategory.Help, true,
            helpContexts, "PageDown", "Ctrl+F");
        Add(ActionIds.HelpPageUpFull, "Scroll one page up in Help", ActionCategory.Help, true,
            helpContexts, "PageUp", "Ctrl+B");
        Add(ActionIds.HelpScrollTopPrefix, "Begin the two-key Help go-to-top command", ActionCategory.Help, true,
            [Context.HelpWindow], "G");
        // HelpWindow checks only e.Key while waiting for the second G, so
        // Shift+G also completes the pending go-to-top gesture in that state.
        Add(ActionIds.HelpScrollTop, "Scroll the Help document to the top", ActionCategory.Help, true,
            [Context.HelpWindowSecondG], "G", "Shift+G");
        Add(ActionIds.HelpScrollBottom, "Scroll the Help document to the bottom", ActionCategory.Help, true,
            [Context.HelpWindow], "Shift+G");
        Add(ActionIds.HelpClose, "Close the Help window", ActionCategory.Help, true,
            helpContexts, "F", "X", "Escape", "Q");

        return new ActionCatalog(definitions);
    }
}
