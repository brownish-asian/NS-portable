using System;
using System.Globalization;

namespace navigationshurely.keyboard;

/// <summary>A stable, human-readable identity for a semantic keyboard action.</summary>
public readonly record struct ActionId
{
    public string Value { get; }

    public ActionId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("An action identifier cannot be empty.", nameof(value));

        Value = value.Trim();
    }

    public override string ToString() => Value;
}

/// <summary>Factory action identifiers used by NavigationShurely.</summary>
public static class ActionIds
{
    public const string ToggleHints = "app.toggle-hints";
    public const string OpenTerminal = "app.open-terminal";
    public const string Quit = "app.quit";
    public const string ExitFreeMove = "app.exit-free-move";
    public const string VerseFontIncrease = "app.verse-font.increase";
    public const string VerseFontDecrease = "app.verse-font.decrease";
    public const string VerseFontRefit = "app.verse-font.refit";

    public const string ModeBook = "navigation.mode.book";
    public const string ModeChapter = "navigation.mode.chapter";
    public const string ModeVerse = "navigation.mode.verse";
    public const string ModeSemicolon = "navigation.mode.semicolon";
    public const string ModeSearch = "navigation.mode.search";

    public const string MoveDown = "navigation.move.down";
    public const string MoveUp = "navigation.move.up";
    public const string MoveAbsolute = "navigation.move.absolute";
    public const string MoveAbsoluteTop = "navigation.move.absolute.top";
    public const string MoveAbsoluteBottom = "navigation.move.absolute.bottom";
    public const string RepeatPreviousMovement = "navigation.move.repeat-previous";

    public const string HistoryPrevious = "navigation.history.previous";
    public const string HistoryNext = "navigation.history.next";
    public const string MarkSetPrefix = "navigation.mark.set-prefix";
    public const string MarkTeleportPrefix = "navigation.mark.teleport-prefix";
    public const string TranslationToggle = "navigation.translation.toggle";
    public const string UiToggle = "navigation.ui.toggle";
    public const string HelpOpen = "navigation.help.open";
    public const string BackgroundNext = "navigation.background.next";
    public const string BackgroundPrevious = "navigation.background.previous";
    public const string InterfaceToggle = "navigation.interface.toggle";

    public const string ClipboardPrefix = "clipboard.prefix";
    public const string ClipboardCopyVerse = "clipboard.copy-verse";
    public const string ClipboardCopyTitle = "clipboard.copy-title";
    public const string ClipboardCopyAll = "clipboard.copy-all";

    public const string InputBackspace = "input.backspace";
    public const string InputDeletePreviousWord = "input.delete-previous-word";

    public const string SearchExit = "search.exit";
    public const string SearchNextState = "search.state.next";
    public const string SearchPreviousState = "search.state.previous";
    public const string SearchSubmit = "search.submit";
    public const string SearchQueryBackspace = "search.query.backspace";
    public const string SearchQueryDeletePreviousWord = "search.query.delete-previous-word";

    public const string SearchFilterSelectBook = "search.filter.select-book";
    public const string SearchFilterSelectChapter = "search.filter.select-chapter";
    public const string SearchFilterSelectVerse = "search.filter.select-verse";
    public const string SearchFilterSelectTestament = "search.filter.select-testament";
    public const string SearchFilterSelectLanguage = "search.filter.select-language";
    public const string SearchFilterSelectOrder = "search.filter.select-order";
    public const string SearchFilterSelectMatchCase = "search.filter.select-match-case";
    public const string SearchFilterRemoveBook = "search.filter.remove-book";
    public const string SearchFilterFinishQuantifier = "search.filter.finish-quantifier";
    public const string SearchFilterFinishQuantifierDown = "search.filter.finish-quantifier-down";
    public const string SearchFilterFinishQuantifierUp = "search.filter.finish-quantifier-up";
    public const string SearchFilterTestamentOld = "search.filter.testament.old";
    public const string SearchFilterTestamentNew = "search.filter.testament.new";
    public const string SearchFilterTestamentRemove = "search.filter.testament.remove";
    public const string SearchFilterLanguageEnglish = "search.filter.language.english";
    public const string SearchFilterLanguageTagalog = "search.filter.language.tagalog";
    public const string SearchFilterLanguageCurrent = "search.filter.language.current";
    public const string SearchFilterOrderAny = "search.filter.order.any";
    public const string SearchFilterOrderStrict = "search.filter.order.strict";
    public const string SearchFilterMatchCaseFalse = "search.filter.match-case.false";
    public const string SearchFilterMatchCaseTrue = "search.filter.match-case.true";

    public const string SearchChoiceSelectResult = "search.choice.select-result";
    public const string SearchChoiceEscapeNoOp = "search.choice.escape-noop";
    public const string SearchChoiceMoveDown20 = "search.choice.move.down-20";
    public const string SearchChoiceMoveUp20 = "search.choice.move.up-20";
    public const string SearchChoiceMoveDown40 = "search.choice.move.down-40";
    public const string SearchChoiceMoveUp40 = "search.choice.move.up-40";
    public const string SearchChoiceGoTopPrefix = "search.choice.go-top-prefix";
    public const string SearchChoiceAbsolutePathRetain = "search.choice.absolute-path.retain";
    public const string SearchChoiceAbsolutePathClear = "search.choice.absolute-path.clear";
    public const string SearchChoiceAbsolutePathExit = "search.choice.absolute-path.exit";
    public const string SearchChoiceAbsolutePathBackspace = "search.choice.absolute-path.backspace";
    public const string SearchChoiceAbsolutePathDeletePreviousWord = "search.choice.absolute-path.delete-previous-word";

    public const string HelpScrollDown = "help.scroll.down";
    public const string HelpScrollUp = "help.scroll.up";
    public const string HelpScrollTopPrefix = "help.scroll.top-prefix";
    public const string HelpScrollTop = "help.scroll.top";
    public const string HelpScrollBottom = "help.scroll.bottom";
    public const string HelpPageDownHalf = "help.page.down-half";
    public const string HelpPageUpHalf = "help.page.up-half";
    public const string HelpPageDownFull = "help.page.down-full";
    public const string HelpPageUpFull = "help.page.up-full";
    public const string HelpClose = "help.close";

    public static ActionId Quantifier(int value) =>
        new($"navigation.quantifier.{value.ToString(CultureInfo.InvariantCulture)}");

    public static ActionId FastQuantifier(int value) =>
        new($"navigation.quantifier.fast.{value.ToString(CultureInfo.InvariantCulture)}");

    public static bool TryGetQuantifierValue(
        ActionId actionId,
        out int value,
        out bool fast)
    {
        const string fastPrefix = "navigation.quantifier.fast.";
        const string regularPrefix = "navigation.quantifier.";

        string? id = actionId.Value;
        if (string.IsNullOrEmpty(id))
        {
            value = 0;
            fast = false;
            return false;
        }

        fast = id.StartsWith(fastPrefix, StringComparison.Ordinal);

        string prefix = fast ? fastPrefix : regularPrefix;
        if (id.StartsWith(prefix, StringComparison.Ordinal) &&
            int.TryParse(id.AsSpan(prefix.Length), NumberStyles.None,
                CultureInfo.InvariantCulture, out value) &&
            value >= 0)
        {
            return true;
        }

        value = 0;
        fast = false;
        return false;
    }
}
