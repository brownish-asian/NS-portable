using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

using navigationshurely.data;
using navigationshurely.normalinput;
using navigationshurely.normalmodels;
using navigationshurely.keyboard;

namespace navigationshurely.list;

/// <summary>
/// Builds the two auxiliary lists used by the main window and owns their
/// visibility rules. It deliberately contains no Avalonia controls: the
/// ViewModel binds to these collections and visibility values.
/// </summary>
public class Manager
{
    private readonly Linguist _linguist;
    private readonly Navigator _navigator;
    private readonly BibleDatabase _database;
    private readonly MapService _keyboardMapService;

    // These control which type of list is currently allowed.
    private bool _globalUiVisible = true;
    private bool _searchUiRequestedVisible;
    private bool _marksVisible;
    private bool _optionsVisible = true;
    private bool _isGuidedLayout = true;

    private static readonly (ActionId ActionId, string Meaning)[] MovementEnderOptions =
    [
        (new ActionId(ActionIds.MoveAbsolute), " - absolute"),
        (new ActionId(ActionIds.MoveDown), " - down"),
        (new ActionId(ActionIds.MoveUp), " - up")
    ];

    // Main (right-hand) list. It is intentionally mixed-type because it
    // contains verses, marks, and navigation suggestions.
    public ObservableCollection<object?> Items { get; private set; } = new();
    public bool Visibility { get; private set; }

    // Bottom (horizontal) list. Search filters are strings; movement endings
    // use MovementEnderEntry so the ViewModel can distinguish the two actions.
    public ObservableCollection<object?> BottomItems { get; private set; } = new();
    public bool BottomVisibility { get; private set; }

    // Tells MainViewModel that either list or its visibility has changed.
    public event Action? ListChanged;

    public Manager(
        Linguist linguist,
        Navigator navigator,
        BibleDatabase database,
        MapService keyboardMapService,
        bool optionsVisible = true,
        bool isGuidedLayout = true)
    {
        _linguist = linguist;
        _navigator = navigator;
        _database = database;
        _keyboardMapService = keyboardMapService;
        _optionsVisible = optionsVisible;
        _isGuidedLayout = isGuidedLayout;

        _linguist.ShowMarks += OnMarksVisibilityChanged;
        _linguist.SearchUiVisibilityChanged += OnSearchUiVisibilityChanged;
        _navigator.SearchUiVisibilityChanged += OnGlobalUiVisibilityChanged;
        _navigator.FiltersHaveChanged += OnFiltersHaveChanged;
        _keyboardMapService.ActiveMapChanged += OnKeyboardMapChanged;

        UpdateList();
    }

    // =========================================================
    // EVENT HANDLERS
    // =========================================================

    private void OnMarksVisibilityChanged(bool visible)
    {
        _marksVisible = visible;
        UpdateList();
    }

    private void OnSearchUiVisibilityChanged(bool visible)
    {
        _searchUiRequestedVisible = visible;
        UpdateList();
    }

    private void OnGlobalUiVisibilityChanged(bool visible)
    {
        _globalUiVisible = visible;
        UpdateList();
    }

    private void OnFiltersHaveChanged()
    {
        UpdateList();
    }

    private void OnKeyboardMapChanged(Map _)
    {
        UpdateList();
    }

    // =========================================================
    // MAIN LIST UPDATE
    // =========================================================

    public void UpdateList()
    {
        State currentState = _linguist.getState();
        List<object?> newItems = new();

        // Match WPF: Guided search displays results as soon as they are
        // available, while Classic search displays them after entering Choice.
        // Navigation hints are intentionally not part of this condition, so
        // turning them off never hides or clears a search-results list.
        bool showSearchResults =
            _searchUiRequestedVisible &&
            _linguist.SearchResultsAvailable &&
            (_isGuidedLayout || currentState == State.Choice);

        if (showSearchResults)
        {
            foreach (Verse verse in _navigator.LocatedVerses())
                newItems.Add(verse);
        }
        else if (!_searchUiRequestedVisible && _marksVisible)
        {
            foreach (var pair in _navigator.BookMarks().OrderBy(pair => pair.Key))
            {
                newItems.Add(new MarkEntry
                {
                    KeyCode = pair.Key,
                    BookId = pair.Value.BookId,
                    Chapter = pair.Value.Chapter,
                    VerseNumber = pair.Value.VerseNumber
                });
            }
        }
        else if (!_searchUiRequestedVisible && !_marksVisible && _optionsVisible)
        {
            UpdateNavigationOptions(newItems, currentState);
        }

        Items = new ObservableCollection<object?>(newItems);

        // Match the WPF behaviour: the right-hand container can remain visible
        // for an active marks view or an enabled navigation-options mode even
        // when that mode currently has no rows. Search results are stricter:
        // they must belong to the current submitted draft and have rows.
        bool showNavigationOptions =
            _optionsVisible &&
            (IsChapterOrVerseMode(currentState) ||
             _linguist.BookAliasSuggestionPrefix() != null ||
             _linguist.AliasSuggestionPrefix() != null);

        Visibility =
            _globalUiVisible &&
            (showSearchResults && newItems.Count > 0 ||
             (!_searchUiRequestedVisible && _marksVisible) ||
             showNavigationOptions);

        UpdateBottomList(currentState);
        ListChanged?.Invoke();
    }

    private void UpdateBottomList(State currentState)
    {
        List<object?> newItems = new();

        bool showSearchFilters =
            _globalUiVisible &&
            _searchUiRequestedVisible;

        bool showMovementEnders =
            _globalUiVisible &&
            _optionsVisible &&
            !_searchUiRequestedVisible &&
            IsChapterOrVerseMode(currentState);

        if (showSearchFilters)
        {
            foreach (string filter in _navigator.GetActiveSearchFilters())
                newItems.Add(filter);
        }
        else if (showMovementEnders)
        {
            Context context = _linguist.GetKeyboardContext();
            foreach ((ActionId actionId, string meaning) in MovementEnderOptions)
            {
                newItems.Add(new MovementEnderEntry
                {
                    ActionId = actionId,
                    Shortcut = GetShortcut(actionId, context),
                    Meaning = meaning
                });
            }
        }

        BottomItems = new ObservableCollection<object?>(newItems);
        BottomVisibility = newItems.Count > 0;
    }

    // =========================================================
    // NAVIGATION OPTION SELECTION
    // =========================================================

    private void UpdateNavigationOptions(List<object?> items, State currentState)
    {
        // BOOK MODE
        string? bookPrefix = _linguist.BookAliasSuggestionPrefix();
        if (bookPrefix != null)
        {
            var suggestions = _linguist.GetBookAliasSuggestions(bookPrefix);
            foreach (var suggestion in suggestions)
            {
                items.Add(new BookNameEntry
                {
                    BookAlias = suggestion.Key,
                    BookId = suggestion.Value,
                    ProperBookName = Verse.GetBookTitle(
                        suggestion.Value,
                        _database.TranslationNumber())
                });
            }
            return;
        }

        // CHAPTER / VERSE MODE
        if (IsChapterOrVerseMode(currentState))
        {
            Context context = _linguist.GetKeyboardContext();
            bool includeFast = context is Context.MainChapterStart or Context.MainVerseStart;

            foreach (var quantifier in _keyboardMapService.Catalog.GetMovementQuantifierActions(includeFast))
            {
                items.Add(new QuantifierEntry
                {
                    ActionId = quantifier.ActionId,
                    Shortcut = GetShortcut(quantifier.ActionId, context),
                    Quantity = quantifier.Quantity,
                    IsFastQuantifier = quantifier.IsFastQuantifier
                });
            }
            return;
        }

        // SEMICOLON MODE
        string? aliasPrefix = _linguist.AliasSuggestionPrefix();
        if (aliasPrefix == null)
            return;

        foreach (AliasSuggestion suggestion in _navigator.GetAliasSuggestions(aliasPrefix))
            items.Add(suggestion);
    }

    private string GetShortcut(ActionId actionId, Context context) =>
        string.Join(" / ", _keyboardMapService.GetEffectiveGestures(actionId, context)
            .Select(GestureParser.FormatForDisplay));

    private static bool IsChapterOrVerseMode(State currentState) =>
        currentState == State.C || currentState == State.V;

    // =========================================================
    // EXTERNAL SETTINGS
    // =========================================================

    public void SetOptionsVisible(bool visible)
    {
        if (_optionsVisible == visible)
            return;

        _optionsVisible = visible;
        UpdateList();
    }

    public void SetGuidedLayout(bool isGuidedLayout)
    {
        if (_isGuidedLayout == isGuidedLayout)
            return;

        _isGuidedLayout = isGuidedLayout;
        UpdateList();
    }
}
