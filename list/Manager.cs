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
    private int _updateBatchDepth;
    private bool _updatePending;
    private RightListMode _lastRightListMode;
    private List<Verse>? _lastSearchResultsSource;
    private int _lastBookmarkVersion = -1;
    private int _lastBookmarkTranslationNumber = -1;
    private State _lastObservedState;
    private bool _lastObservedGuidedLayout;
    private bool _hasObservedViewState;

    private readonly record struct NavigationOptionsCacheKey(
        State State,
        Context Context,
        string? BookAliasPrefix,
        string? VerseAliasPrefix,
        int TranslationNumber,
        Map Map);

    private readonly record struct MovementEnderCacheKey(Map Map, Context Context);

    private NavigationOptionsCacheKey? _navigationOptionsCacheKey;
    private IReadOnlyList<object?>? _navigationOptionsCache;
    private MovementEnderCacheKey? _movementEnderCacheKey;
    private ObservableCollection<object?>? _movementEnderCache;
    private readonly Dictionary<(ActionId ActionId, Context Context), string> _shortcutCache = new();

    private enum RightListMode
    {
        None,
        SearchResults,
        Bookmarks,
        NavigationOptions
    }

    private static readonly (ActionId ActionId, string Meaning)[] MovementEnderOptions =
    [
        (new ActionId(ActionIds.MoveAbsolute), " - absolute"),
        (new ActionId(ActionIds.MoveDown), " - down"),
        (new ActionId(ActionIds.MoveUp), " - up")
    ];

    // Main (right-hand) list. It is intentionally mixed-type because it
    // contains verses, marks, and navigation suggestions.
    // Search results are already an indexed List<Verse>. Keep that list as the
    // ItemsSource instead of copying every row into a second collection.
    // IReadOnlyList is sufficient for Avalonia's ListBox and preserves the
    // existing virtualized item presentation.
    public IReadOnlyList<object?> Items { get; private set; } = Array.Empty<object?>();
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
        // MainViewModel subscribes to ListChanged after constructing Manager.
        // Its first InterfaceUpdate (when the view loads) performs the initial
        // population so that the initial notification is not lost.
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
        if (!visible)
            ClearNavigationHintCaches();
        UpdateList();
    }

    private void OnFiltersHaveChanged()
    {
        UpdateList();
    }

    private void OnKeyboardMapChanged(Map _)
    {
        _shortcutCache.Clear();
        _navigationOptionsCacheKey = null;
        _navigationOptionsCache = null;
        _movementEnderCacheKey = null;
        _movementEnderCache = null;
        UpdateList();
    }

    /// <summary>
    /// Invalidates materialized alias/book suggestions after the mutable alias
    /// catalogue changes. The next normal list update rebuilds them once.
    /// </summary>
    public void InvalidateNavigationOptions()
    {
        _navigationOptionsCacheKey = null;
        _navigationOptionsCache = null;
    }

    // =========================================================
    // MAIN LIST UPDATE
    // =========================================================

    /// <summary>
    /// Groups synchronous parser/navigator events belonging to one user input.
    /// Their individual refresh requests are collapsed into one rebuild at the
    /// end of the operation.
    /// </summary>
    public void BeginUpdateBatch() => _updateBatchDepth++;

    public void EndUpdateBatch()
    {
        if (_updateBatchDepth <= 0)
            throw new InvalidOperationException("No list-update batch is active.");

        _updateBatchDepth--;
        if (_updateBatchDepth == 0 && _updatePending)
        {
            _updatePending = false;
            RebuildLists();
        }
    }

    public void UpdateList()
    {
        if (_updateBatchDepth > 0)
        {
            _updatePending = true;
            return;
        }

        RebuildLists();
    }

    private void RebuildLists()
    {
        // Once disabled hints have been cleared, ordinary B/C/V/S navigation
        // has no auxiliary-list work to do. Keep this guard here (rather than
        // only in UpdateList) so batched parser events take the same fast path.
        // With visible UI, search and bookmark views intentionally bypass
        // this guard because they own real result/data lists.
        if (CanSkipNavigationHintRebuild())
            return;

        State currentState = _linguist.getState();
        bool viewStateChanged =
            !_hasObservedViewState ||
            currentState != _lastObservedState ||
            _isGuidedLayout != _lastObservedGuidedLayout;
        _lastObservedState = currentState;
        _lastObservedGuidedLayout = _isGuidedLayout;
        _hasObservedViewState = true;

        // Match WPF: Guided search displays results as soon as they are
        // available, while Classic search displays them after entering Choice.
        // Navigation hints are intentionally not part of this condition, so
        // turning them off never hides or clears search results. The global
        // visibility switch still suppresses the auxiliary result surface.
        bool showSearchResults =
            _globalUiVisible &&
            _searchUiRequestedVisible &&
            _linguist.SearchResultsAvailable &&
            (_isGuidedLayout || currentState == State.Choice);

        bool rightItemsChanged = false;
        int rightItemCount;

        if (showSearchResults)
        {
            // LocatedVerses is the current filtered List<Verse>. Reuse it as
            // the ItemsSource; copying it into an ObservableCollection made
            // every new filter allocate and enumerate the entire result set.
            List<Verse> results = _navigator.LocatedVerses();
            if (_lastRightListMode != RightListMode.SearchResults ||
                !ReferenceEquals(results, _lastSearchResultsSource))
            {
                Items = results;
                rightItemsChanged = true;
            }

            _lastRightListMode = RightListMode.SearchResults;
            _lastSearchResultsSource = results;
            rightItemCount = results.Count;
        }
        else if (_globalUiVisible && !_searchUiRequestedVisible && _marksVisible)
        {
            int bookmarkVersion = _navigator.BookmarkVersion;
            int translationNumber = _database.TranslationNumber();
            bool translationChanged =
                _lastRightListMode == RightListMode.Bookmarks &&
                _lastBookmarkTranslationNumber != translationNumber;
            if (_lastRightListMode != RightListMode.Bookmarks ||
                _lastBookmarkVersion != bookmarkVersion ||
                translationChanged)
            {
                List<object?> newItems = new();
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

                // MarkEntry.VerseText is a computed display property rather
                // than an observable one. Force a new source after translation
                // changes so the visible book names are refreshed as well.
                if (translationChanged)
                {
                    Items = new ObservableCollection<object?>(newItems);
                    rightItemsChanged = true;
                }
                else
                {
                    Items = ReplaceItemsIfDifferent(Items, newItems, out rightItemsChanged);
                }
            }

            _lastRightListMode = RightListMode.Bookmarks;
            _lastSearchResultsSource = null;
            _lastBookmarkVersion = bookmarkVersion;
            _lastBookmarkTranslationNumber = translationNumber;
            rightItemCount = Items.Count;
        }
        else if (!_searchUiRequestedVisible &&
                 !_marksVisible &&
                 _globalUiVisible &&
                 _optionsVisible &&
                 IsNavigationHintState(currentState))
        {
            NavigationOptionsCacheKey key = new(
                currentState,
                _linguist.GetKeyboardContext(),
                _linguist.BookAliasSuggestionPrefix(),
                _linguist.AliasSuggestionPrefix(),
                _database.TranslationNumber(),
                _keyboardMapService.ActiveMap);

            if (_navigationOptionsCache is null ||
                _navigationOptionsCacheKey != key)
            {
                List<object?> newItems = new();
                UpdateNavigationOptions(newItems, currentState);
                _navigationOptionsCache = new ObservableCollection<object?>(newItems);
                _navigationOptionsCacheKey = key;
            }

            IReadOnlyList<object?> cachedItems = _navigationOptionsCache;
            rightItemsChanged = !ReferenceEquals(Items, cachedItems);
            Items = cachedItems;
            _lastRightListMode = RightListMode.NavigationOptions;
            _lastSearchResultsSource = null;
            rightItemCount = Items.Count;
        }
        else
        {
            if (_lastRightListMode != RightListMode.None || Items.Count > 0)
                Items = ReplaceItemsIfDifferent(Items, Array.Empty<object?>(), out rightItemsChanged);

            _lastRightListMode = RightListMode.None;
            _lastSearchResultsSource = null;
            rightItemCount = Items.Count;
        }

        // Match the WPF behaviour: the right-hand container can remain visible
        // for an active marks view or an enabled navigation-options mode even
        // when that mode currently has no rows. Search results are stricter:
        // they must belong to the current submitted draft and have rows.
        bool showNavigationOptions =
            _globalUiVisible &&
            _optionsVisible &&
            IsNavigationHintState(currentState) &&
            (IsChapterOrVerseMode(currentState) ||
             (currentState == State.B && _linguist.BookAliasSuggestionPrefix() != null) ||
             (currentState == State.S && _linguist.AliasSuggestionPrefix() != null));

        bool newVisibility =
            _globalUiVisible &&
            (showSearchResults && rightItemCount > 0 ||
             (!_searchUiRequestedVisible && _marksVisible) ||
             showNavigationOptions);
        bool rightVisibilityChanged = Visibility != newVisibility;
        Visibility = newVisibility;

        bool bottomChanged = UpdateBottomList(currentState);
        // The ViewModel also uses this signal for state-dependent Guided/Classic
        // presentation and for the one-time scroll when Guided results enter
        // Choice. Those transitions matter even when the underlying collection
        // and its visibility can be reused unchanged.
        if (rightItemsChanged || rightVisibilityChanged || bottomChanged || viewStateChanged)
            ListChanged?.Invoke();
    }

    private bool UpdateBottomList(State currentState)
    {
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
            IReadOnlyList<string> filters = _navigator.GetActiveSearchFilters();
            BottomItems = ReplaceItemsIfDifferent(BottomItems, filters, out bool filterItemsChanged);
            bool filterVisibilityChanged = BottomVisibility != (filters.Count > 0);
            BottomVisibility = filters.Count > 0;
            return filterItemsChanged || filterVisibilityChanged;
        }
        else if (showMovementEnders)
        {
            Context context = _linguist.GetKeyboardContext();
            MovementEnderCacheKey key = new(_keyboardMapService.ActiveMap, context);
            if (_movementEnderCache is null || _movementEnderCacheKey != key)
            {
                List<object?> newItems = new();
                foreach ((ActionId actionId, string meaning) in MovementEnderOptions)
                {
                    newItems.Add(new MovementEnderEntry
                    {
                        ActionId = actionId,
                        Shortcut = GetShortcut(actionId, context),
                        Meaning = meaning
                    });
                }

                _movementEnderCache = new ObservableCollection<object?>(newItems);
                _movementEnderCacheKey = key;
            }

            bool movementItemsChanged = !ReferenceEquals(BottomItems, _movementEnderCache);
            BottomItems = _movementEnderCache;
            bool movementVisibility = BottomItems.Count > 0;
            bool movementVisibilityChanged = BottomVisibility != movementVisibility;
            BottomVisibility = movementVisibility;
            return movementItemsChanged || movementVisibilityChanged;
        }

        BottomItems = ReplaceItemsIfDifferent(BottomItems, Array.Empty<object?>(), out bool itemsChanged);
        bool visibilityChanged = BottomVisibility;
        BottomVisibility = false;
        return itemsChanged || visibilityChanged;
    }

    private static ObservableCollection<object?> ReplaceItemsIfDifferent(
        ObservableCollection<object?> current,
        IReadOnlyList<object?> replacement,
        out bool changed)
    {
        IReadOnlyList<object?> result = ReplaceItemsIfDifferent(
            (IReadOnlyList<object?>)current,
            replacement,
            out changed);
        return (ObservableCollection<object?>)result;
    }

    private static IReadOnlyList<object?> ReplaceItemsIfDifferent(
        IReadOnlyList<object?> current,
        IReadOnlyList<object?> replacement,
        out bool changed)
    {
        if (current.Count == replacement.Count)
        {
            bool same = true;
            for (int i = 0; i < replacement.Count; i++)
            {
                if (!ItemsEquivalent(current[i], replacement[i]))
                {
                    same = false;
                    break;
                }
            }

            if (same)
            {
                changed = false;
                return current;
            }
        }

        // Replace only on a real content change. The view receives one source
        // replacement rather than a stream of per-row collection mutations.
        changed = true;
        return new ObservableCollection<object?>(replacement);
    }

    private static bool ItemsEquivalent(object? left, object? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left == null || right == null || left.GetType() != right.GetType())
            return false;

        return (left, right) switch
        {
            (string a, string b) => string.Equals(a, b, StringComparison.Ordinal),
            (BookNameEntry a, BookNameEntry b) =>
                a.BookId == b.BookId && a.BookAlias == b.BookAlias && a.ProperBookName == b.ProperBookName,
            (MarkEntry a, MarkEntry b) =>
                a.KeyCode == b.KeyCode && a.BookId == b.BookId &&
                a.Chapter == b.Chapter && a.VerseNumber == b.VerseNumber,
            (QuantifierEntry a, QuantifierEntry b) =>
                a.ActionId.Equals(b.ActionId) && a.Shortcut == b.Shortcut &&
                a.Quantity == b.Quantity && a.IsFastQuantifier == b.IsFastQuantifier,
            (MovementEnderEntry a, MovementEnderEntry b) =>
                a.ActionId.Equals(b.ActionId) && a.Shortcut == b.Shortcut && a.Meaning == b.Meaning,
            (AliasSuggestion a, AliasSuggestion b) =>
                a.Alias == b.Alias && a.VerseTitle == b.VerseTitle,
            _ => Equals(left, right)
        };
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

    private string GetShortcut(ActionId actionId, Context context)
    {
        var key = (actionId, context);
        if (_shortcutCache.TryGetValue(key, out string? cached))
            return cached;

        IReadOnlyList<Gesture> gestures = _keyboardMapService.GetEffectiveGestures(actionId, context);
        string label;
        if (gestures.Count == 0)
        {
            label = string.Empty;
        }
        else
        {
            string[] formatted = new string[gestures.Count];
            for (int i = 0; i < gestures.Count; i++)
                formatted[i] = GestureParser.FormatForDisplay(gestures[i]);
            label = string.Join(" / ", formatted);
        }

        _shortcutCache.Add(key, label);
        return label;
    }

    private static bool IsChapterOrVerseMode(State currentState) =>
        currentState == State.C || currentState == State.V;

    private static bool IsNavigationHintState(State currentState) =>
        currentState is State.B or State.C or State.V or State.S;

    private bool CanSkipNavigationHintRebuild()
    {
        // The global visibility switch suppresses every auxiliary list. Once
        // those sources have been cleared, no list work is required until the
        // user restores visibility. With global UI on, this fast path is
        // limited to normal navigation while navigation hints are disabled.
        bool noMaterializedLists =
            _lastRightListMode == RightListMode.None &&
            Items.Count == 0 &&
            !Visibility &&
            BottomItems.Count == 0 &&
            !BottomVisibility;

        if (!noMaterializedLists)
            return false;

        if (!_globalUiVisible)
            return true;

        return !_optionsVisible &&
            !_searchUiRequestedVisible &&
            !_marksVisible &&
            IsNavigationHintState(_linguist.getState());
    }

    // =========================================================
    // EXTERNAL SETTINGS
    // =========================================================

    public void SetOptionsVisible(bool visible)
    {
        if (_optionsVisible == visible)
            return;

        _optionsVisible = visible;

        // Navigation hints are presentation-only. When they are switched off,
        // release their materialized rows and caches instead of merely hiding
        // the controls that display them. Search results, search filters and
        // bookmarks have separate paths and are deliberately left untouched.
        if (!visible)
            ClearNavigationHintCaches();

        UpdateList();
    }

    private void ClearNavigationHintCaches()
    {
        _navigationOptionsCacheKey = null;
        _navigationOptionsCache = null;
        _movementEnderCacheKey = null;
        _movementEnderCache = null;
        _shortcutCache.Clear();

        // Semicolon-alias suggestions are display data only. Linguist keeps
        // its own parser/prefix validation, so clearing this cache cannot
        // change which navigation commands are accepted.
        _navigator.InvalidateAliasSuggestionCache();
    }

    public void SetGuidedLayout(bool isGuidedLayout)
    {
        if (_isGuidedLayout == isGuidedLayout)
            return;

        _isGuidedLayout = isGuidedLayout;
        UpdateList();
    }
}
