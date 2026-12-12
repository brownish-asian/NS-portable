using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

using navigationshurely.data;
using navigationshurely.normalinput;
using navigationshurely.normalmodels;

namespace navigationshurely.list;

public class Manager
{
    private readonly Linguist _linguist;
    private readonly Navigator _navigator;
    private readonly BibleDatabase _database;

    // These control which type of list is currently allowed.
    private bool _globalUiVisible = true;
    private bool _searchUiRequestedVisible = false;
    private bool _marksVisible = false;
    private bool _optionsVisible = true;

    // The actual list that MainViewModel receives.
    public ObservableCollection<object?> Items { get; private set; } = new();

    // Whether the right-hand list should currently be visible.
    public bool Visibility { get; private set; } = false;

    // Tells MainViewModel that the list or its visibility has changed.
    public event Action? ListChanged;


    public Manager(
        Linguist linguist,
        Navigator navigator,
        BibleDatabase database)
    {
        _linguist = linguist;
        _navigator = navigator;
        _database = database;

        // Listen for changes that originate outside Manager.
        _linguist.ShowMarks += OnMarksVisibilityChanged;
        _linguist.SearchUiVisibilityChanged += OnSearchUiVisibilityChanged;

        // Navigator uses this event when global UI visibility changes.
        _navigator.SearchUiVisibilityChanged += OnGlobalUiVisibilityChanged;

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


    // =========================================================
    // MAIN LIST UPDATE
    // =========================================================

    public void UpdateList()
    {
        List<object?> newItems = new();

        State currentState = _linguist.getState();


        // =====================================================
        // 1. SEARCH RESULTS
        // =====================================================

        bool showSearchResults =
            _searchUiRequestedVisible &&
            _linguist.SearchResultsAvailable &&
            currentState == State.Choice;

        if (showSearchResults)
        {
            foreach (Verse verse in _navigator.LocatedVerses())
            {
                newItems.Add(verse);
            }
        }


        // =====================================================
        // 2. SAVED MARKS
        // =====================================================

        else if (!_searchUiRequestedVisible && _marksVisible)
        {
            foreach (var pair in _navigator.BookMarks()
                .OrderBy(pair => pair.Key))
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


        // =====================================================
        // 3. NAVIGATION OPTIONS
        // =====================================================

        else if (
            !_searchUiRequestedVisible &&
            !_marksVisible &&
            _optionsVisible)
        {
            UpdateNavigationOptions(newItems, currentState);
        }


        // =====================================================
        // 4. APPLY RESULTS
        // =====================================================

        Items = new ObservableCollection<object?>(newItems);

        Visibility =
            _globalUiVisible &&
            newItems.Count > 0;

        ListChanged?.Invoke();
    }


    // =========================================================
    // NAVIGATION OPTION SELECTION
    // =========================================================

    private void UpdateNavigationOptions(
        List<object?> items,
        State currentState)
    {
        // -----------------------------------------------------
        // BOOK MODE
        // -----------------------------------------------------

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


        // -----------------------------------------------------
        // CHAPTER / VERSE MODE
        // -----------------------------------------------------

        if (currentState == State.C || currentState == State.V)
        {
            var quantifiers = _linguist.GetMovementQuantifierOptions();

            foreach (var quantifier in quantifiers)
            {
                items.Add(new QuantifierEntry
                {
                    Char = quantifier.Key,

                    Quantity = quantifier.Value,

                    IsFastQuantifier = quantifier.Value >= 10
                });
            }

            return;
        }


        // -----------------------------------------------------
        // SEMICOLON MODE
        // -----------------------------------------------------

        string? aliasPrefix = _linguist.AliasSuggestionPrefix();

        if (aliasPrefix != null)
        {
            var suggestions = _navigator.GetAliasSuggestions(aliasPrefix);

            foreach (AliasSuggestion suggestion in suggestions)
            {
                items.Add(suggestion);
            }
        }
    }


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
}