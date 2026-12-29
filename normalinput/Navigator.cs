using System;
using System.Linq;
using navigationshurely.normalmodels;
using navigationshurely.data;
using navigationshurely.list;
using System.Collections.Generic;
using Avalonia.Media;

namespace navigationshurely.normalinput;

public class Navigator
{
    private const int PsalmsBookId = 19;
    private const int FirstPsalmsChapter = 100;
    private const int LastPsalmsChapter = 150;

    private const int TagalogTranslationId = 1;
    private const int EnglishTranslationId = 2;

    private readonly BibleDatabase _database;
    private readonly record struct VerseKey(int BookId, int Chapter, int VerseNumber);

    // History stores locations, not full bilingual Verse objects. The active
    // CurrentVerse remains a separate UI wrapper with its own selection state.
    private List<VerseKey> History;
    private int indexVisited;
    private int maxUndos = 100;
    // Search collections are always valid, even before the first search.
    // The original null state made an early Enter in Choice mode crash.
    private List<Verse> locatedVerses = new();
    private List<Verse> filteringListedVerses = new();
    private List<Verse>? filteredSourceResults;
    private string lastAppliedSearchPortion = string.Empty;
    private readonly record struct SearchFilterDisplayKey(
        int? BookId,
        int? Chapter,
        int? Verse,
        Testament? Testament,
        bool UseCurrentTranslation,
        int TranslationId,
        SearchMode SearchMode,
        bool CaseSensitive,
        int ActiveTranslation);
    private SearchFilterDisplayKey? _activeSearchFiltersKey;
    private IReadOnlyList<string>? _activeSearchFiltersCache;
    private const int AliasSuggestionCacheCapacity = 16;
    private readonly Dictionary<(string Prefix, int TranslationNumber), LinkedListNode<AliasSuggestionCacheEntry>> _aliasSuggestionCache = new();
    private readonly LinkedList<AliasSuggestionCacheEntry> _aliasSuggestionCacheLru = new();
    private sealed record AliasSuggestionCacheEntry(
        (string Prefix, int TranslationNumber) Key,
        IReadOnlyList<AliasSuggestion> Suggestions);
    private int choiceVerseIndex = 0;
    private Verse? selectedSearchVerse;
    private long searchResultsVersion;

    /// <summary>Changes whenever the active result sequence is replaced or filtered.</summary>
    public long SearchResultsVersion => searchResultsVersion;
    private SearchRequest? userRequest;
    private bool isGlobalUiVisible;
    private string searchQuery = string.Empty;
    private string searchPortion = string.Empty;
    private EntireCommandStatus validityCheck;
    private Dictionary<int, VerseReference> markedVerses;
    private readonly AliasCatalogue _aliasCatalog;

    public event Action? HelpRequested;
    public event Action? CopyVerseText;
    public event Action? CopyVerseName;
    public event Action? CopyBothTitleAndText;
    public event Action? InterfaceChange;
    public event Action<State>? DisplaySearchResults;
    public event Action? FiltersHaveChanged;
    public event Action<bool>? SearchUiVisibilityChanged;
    public event Action? UserScrolledSomewhere;
    public event Action<Direct>? ChangeBackgroundPlease;


    public Verse CurrentVerse { get; private set; }
    public int BookmarkVersion { get; private set; }

    /// <summary>Uses the same global-UI state path as the ;0 navigation command.</summary>
    public void ToggleGlobalUi()
    {
        isGlobalUiVisible = !isGlobalUiVisible;
        SearchUiVisibilityChanged?.Invoke(isGlobalUiVisible);
    }

    /// <summary>Uses the same built-in English/Tagalog toggle as the ;x command.</summary>
    public void SwitchTranslation() => TranslationChange();

    public Navigator(
        BibleDatabase database,
        Dictionary<int, VerseReference> markedVerses,
        int defaultBook,
        int defaultChapter,
        int defaultVerse,
        AliasCatalogue aliasCatalog)
    {
        _database = database;
        _aliasCatalog = aliasCatalog;

        Verse? initialVerse = _database.GetVerse(
            defaultBook,
            defaultChapter,
            defaultVerse);

        // If the saved location is unavailable, start at the first valid verse.
        if (initialVerse == null)
        {
            var first = _database.GetFirstVerseLocation();
            initialVerse = _database.GetVerse(first.BookId, first.Chapter, first.VerseNumber);
        }

        CurrentVerse = initialVerse
            ?? throw new InvalidOperationException("Could not load the first verse of the active translation.");

        History = [new VerseKey(
            CurrentVerse.BookId,
            CurrentVerse.Chapter,
            CurrentVerse.VerseNumber)];

        validityCheck = EntireCommandStatus.Valid;
        isGlobalUiVisible = true;
        searchQuery = string.Empty;
        this.markedVerses = markedVerses ?? new Dictionary<int, VerseReference>();
    }

    //==========================================================================================================================
    //                                                 ACTUAL NAVIGATION METHODS!
    //==========================================================================================================================

    // =========================================================
    // COMMAND PROCESSING
    // =========================================================

    public void ProcessCommand(Command command)
    {
        validityCheck = EntireCommandStatus.Valid;
        switch (command.Mode)
        {
            case State.V:
                ProcessVerseCommand(command);
                break;

            case State.C:
                ProcessChapterCommand(command);
                break;

            case State.B:
                ProcessBookCommand(command);
                break;

            case State.S:
                ProcessSemicolonCommand(command);
                break;

            case State.Choice:
                ProcessChoiceCommand(command);
                break;

            default:
                ProcessSearchCommand(command);
                break;
        }

    }

    private void ProcessVerseCommand(Command command)
    {
        switch (command.Direction)
        {
            case Direct.Down:
                NextVerse(command.Quantity);
                break;

            case Direct.Up:
                PreviousVerse(command.Quantity);
                break;

            case Direct.Absolute:
                {
                    // Verse-number interpolation is chapter-local: when a user
                    // requests a verse number that does not exist in this
                    // translation, land on the nearest real verse in the same
                    // chapter (ties prefer the lower verse number).
                    var destination = _database.GetClosestVerseInChapter(
                        CurrentVerse.BookId,
                        CurrentVerse.Chapter,
                        command.Quantity);

                    if (!SetCurrentVerseAt(
                        destination.BookId,
                        destination.Chapter,
                        destination.VerseNumber))
                    {
                        throw new InvalidOperationException(
                            "The current chapter does not contain a usable verse.");
                    }
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(command.Direction));
        }
    }

    private void ProcessChapterCommand(Command command)
    {
        switch (command.Direction)
        {
            case Direct.Down:
                NextChapter(command.Quantity);
                break;

            case Direct.Up:
                PreviousChapter(command.Quantity);
                break;

            case Direct.Absolute:
                {
                    // Chapters 100 through 150 uniquely identify Psalms in this
                    // Bible database. Treat those absolute chapter requests as a
                    // direct route to Psalms even when another book is selected.
                    int destinationBookId =
                        command.Quantity >= FirstPsalmsChapter &&
                        command.Quantity <= LastPsalmsChapter
                            ? PsalmsBookId
                            : CurrentVerse.BookId;

                    GoTo(
                        destinationBookId,
                        command.Quantity,
                        CurrentVerse.VerseNumber);
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(command.Direction));
        }
    }

    private void ProcessBookCommand(Command command)
    {
        switch (command.Direction)
        {
            case Direct.Down:
                NextBook(command.Quantity);
                break;

            case Direct.Up:
                PreviousBook(command.Quantity);
                break;

            case Direct.Absolute:
                GoTo(command.Quantity, CurrentVerse.Chapter, CurrentVerse.VerseNumber);
                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(command.Direction));
        }
    }

    private void ProcessSearchCommand(Command command)
    {
        string search = command.SearchText ?? string.Empty;
        if (string.IsNullOrWhiteSpace(search))
            return;

        userRequest = ParseSearch(search);
        FiltersHaveChanged?.Invoke();

        if (command.Quantity == 0)
        {
            AbsoluteSearch();
        }
    }

    private void ProcessSemicolonCommand(Command command)
    {
        switch (command.Direction)
        {
            case Direct.Down:
                if (command.Quantity == 0)
                    BackInTime();
                break;

            case Direct.Up:
                if (command.Quantity == 0)
                    ForwardInTime();
                break;

            case Direct.Absolute:
                switch (command.Quantity)
                {
                    case 200:
                        TranslationChange();
                        break;

                    case 300:
                        ToggleGlobalUi();
                        break;

                    case 400:
                        // KeepCurrentVerse();
                        HelpRequested?.Invoke();
                        break;

                    case 500:
                        CopyVerseText?.Invoke();
                        break;

                    case 600:
                        CopyVerseName?.Invoke();
                        break;

                    case 700:
                        ChangeBackgroundPlease?.Invoke(Direct.Up);
                        break;
                    case 800:
                        ChangeBackgroundPlease?.Invoke(Direct.Down);
                        break;
                    case 900:
                        CopyBothTitleAndText?.Invoke();
                        break;
                    case 1000:
                        InterfaceChange?.Invoke();
                        break;
                    default:
                        if (command.Quantity > 127)
                            AliasPosition(command.Quantity);
                        else if (command.Quantity > 0)
                            SetMarkVerse(command.Quantity);
                        else if (command.Quantity < 0)
                            TeleportToMarkVerse(command.Quantity);
                        break;
                }
                break;

            default:
                break;
        }
    }

    private void ProcessChoiceCommand(Command command)
    {
        switch (command.Direction)
        {
            case Direct.Absolute:
                if (command.Quantity == 0)
                {
                    ChoiceMade();
                }
                else
                {
                    searchPortion = command.SearchText ?? string.Empty;
                    UpdateFilteredVerses();
                    DisplaySearchResults?.Invoke(command.Mode);
                    UserScrolledSomewhere?.Invoke();
                }
                break;
            case Direct.Up:
                if (command.Quantity == 0)
                {
                    GCommand(false);
                    break;
                }
                else
                {
                    PanUpAndDown(command.Direction, command.Quantity);
                    break;
                }
            case Direct.Down:
                if (command.Quantity == 0)
                {
                    GCommand(true);
                    break;
                }
                else
                {
                    PanUpAndDown(command.Direction, command.Quantity);
                    break;
                }
        }
    }

    //==========================================================================================================================
    //                                                 HELPERS
    //==========================================================================================================================

    public int VerseEncodedNumber()
    {
        int bookPart = CurrentVerse.BookId;
        int chapterPart = CurrentVerse.Chapter;
        int versePart = CurrentVerse.VerseNumber;
        return bookPart * 1000000 + chapterPart * 1000 + versePart;
    }

    public Dictionary<int, VerseReference> BookMarks()
    {
        return markedVerses;
    }

    public void SetCurrentVerse(Verse verse)
    {
        // Keep mouse selection and keyboard selection synchronized. A clicked
        // search result becomes the current highlighted row, so subsequent
        // j/k/G navigation continues from the verse the user actually chose.
        int clickedIndex = filteringListedVerses.FindIndex(candidate =>
            candidate.BookId == verse.BookId &&
            candidate.Chapter == verse.Chapter &&
            candidate.VerseNumber == verse.VerseNumber);

        if (clickedIndex >= 0)
        {
            choiceVerseIndex = clickedIndex;
            SetSelectedSearchVerse(filteringListedVerses[choiceVerseIndex]);
        }

        // Search results are location-only objects. Resolve full biblical data
        // only when the result becomes the active verse.
        if (!SetCurrentVerseAt(
            verse.BookId,
            verse.Chapter,
            verse.VerseNumber))
        {
            throw new InvalidOperationException(
                "The selected search result no longer exists in the database.");
        }
    }

    private bool SetCurrentVerseAt(int bookId, int chapter, int verseNumber)
    {
        // A command that clamps or wraps back to the current location should
        // not allocate another wrapper or touch SQLite/cache state.
        if (CurrentVerse.BookId == bookId &&
            CurrentVerse.Chapter == chapter &&
            CurrentVerse.VerseNumber == verseNumber)
        {
            return true;
        }

        Verse? destination = _database.GetVerse(bookId, chapter, verseNumber);
        if (destination == null)
            return false;

        CurrentVerse = destination;
        Visit(CurrentVerse);
        return true;
    }

    public bool SetCurrentVerseByAlias(string alias)
    {
        // Resolve the alias into its encoded verse reference.
        if (!_aliasCatalog.TryResolve(alias, out int reference))
            return false;

        // Navigate to the actual verse.
        return AliasPosition(reference);
    }

    // =========================================================
    // SEARCH FUNCTIONALITY
    // =========================================================

    private void AbsoluteSearch()
    {
        // Every absolute search must follow ParseSearch. Fail explicitly if
        // that invariant is ever broken instead of passing a null request on.
        SearchRequest request = userRequest
            ?? throw new InvalidOperationException(
                "A search request must be parsed before executing a search.");

        // Only one result is selected at a time. Deselect that item rather
        // than notifying every observable row before replacing a large result set.
        SetSelectedSearchVerse(null);

        locatedVerses = _database.Search(request);
        filteringListedVerses = locatedVerses;
        searchPortion = string.Empty;
        filteredSourceResults = locatedVerses;
        lastAppliedSearchPortion = string.Empty;
        choiceVerseIndex = 0;
        unchecked { searchResultsVersion++; }

        SetSelectedSearchVerse(
            filteringListedVerses.Count > 0 ? filteringListedVerses[0] : null);
        DisplaySearchResults?.Invoke(State.Choice);
        UserScrolledSomewhere?.Invoke();
    }

    private void ChoiceMade()
    {
        if (filteringListedVerses.Count == 0)
            return;

        if (choiceVerseIndex < 0 ||
            choiceVerseIndex >= filteringListedVerses.Count)
        {
            return;
        }
        Verse verse = filteringListedVerses[choiceVerseIndex];
        GoTo(verse.BookId, verse.Chapter, verse.VerseNumber);
    }

    private void PanUpAndDown(Direct direction, int amount)
    {
        if (filteringListedVerses.Count == 0)
            return;

        // Keep the old index safe even if a previous filter/search changed
        // the result count between navigation commands.
        choiceVerseIndex = Math.Clamp(
            choiceVerseIndex,
            0,
            filteringListedVerses.Count - 1);

        // Promote before negation/addition: amount can be Int32.MinValue,
        // for which multiplying by -1 would overflow and wrap the direction.
        long signedAmount = direction == Direct.Up ? -(long)amount : amount;
        int newIndex = (int)Math.Clamp(
            (long)choiceVerseIndex + signedAmount,
            0L,
            filteringListedVerses.Count - 1L);

        if (newIndex == choiceVerseIndex)
            return;

        choiceVerseIndex = newIndex;
        SetSelectedSearchVerse(filteringListedVerses[choiceVerseIndex]);
        UserScrolledSomewhere?.Invoke();
    }

    private void GCommand(bool isItLast)
    {
        if (filteringListedVerses.Count == 0)
            return;

        choiceVerseIndex = Math.Clamp(
            choiceVerseIndex,
            0,
            filteringListedVerses.Count - 1);

        choiceVerseIndex = isItLast
            ? filteringListedVerses.Count - 1
            : 0;
        SetSelectedSearchVerse(filteringListedVerses[choiceVerseIndex]);
        UserScrolledSomewhere?.Invoke();
    }

    private void UpdateFilteredVerses()
    {
        if (string.IsNullOrEmpty(searchPortion))
        {
            filteringListedVerses = locatedVerses;
        }
        else
        {
            // Translation is stable for this synchronous filter pass. Use the
            // same formatted reference as Verse.ToString(), but match in a stack
            // buffer so a broad result set does not allocate one string per row
            // for every character typed.
            // A longer substring filter can only retain rows that matched the
            // preceding substring. Scan that smaller candidate set instead
            // of revisiting the original search result list on each character.
            // Shortening/replacing the filter or replacing the result source
            // naturally falls back to the complete unfiltered collection.
            bool extendsPreviousFilter =
                ReferenceEquals(filteredSourceResults, locatedVerses) &&
                searchPortion.Length > lastAppliedSearchPortion.Length &&
                searchPortion.StartsWith(lastAppliedSearchPortion, StringComparison.OrdinalIgnoreCase);

            IReadOnlyList<Verse> candidates = extendsPreviousFilter
                ? filteringListedVerses
                : locatedVerses;

            int translationNumber = _database.TranslationNumber();
            var filtered = new List<Verse>();
            foreach (Verse verse in candidates)
            {
                if (verse.ReferenceContains(searchPortion, translationNumber))
                    filtered.Add(verse);
            }
            filteringListedVerses = filtered;
        }

        filteredSourceResults = locatedVerses;
        lastAppliedSearchPortion = searchPortion;

        choiceVerseIndex = 0;
        SetSelectedSearchVerse(
            filteringListedVerses.Count > 0 ? filteringListedVerses[0] : null);
        unchecked { searchResultsVersion++; }
    }

    private void SetSelectedSearchVerse(Verse? verse)
    {
        if (ReferenceEquals(selectedSearchVerse, verse))
            return;

        if (selectedSearchVerse is not null)
            selectedSearchVerse.Selected = false;

        selectedSearchVerse = verse;
        if (selectedSearchVerse is not null)
            selectedSearchVerse.Selected = true;
    }

    public List<Verse> LocatedVerses()
    {
        return filteringListedVerses;
    }

    public string ActualSearchQuery()
    {
        return searchQuery;
    }

    public int SelectedSearchIndex()
    {
        return choiceVerseIndex;
    }

    private SearchRequest ParseSearch(string search)
    {
        string[] parts = search.Split(
            ',',
            StringSplitOptions.None
        );

        if (parts.Length != 8)
            throw new ArgumentException(
                "Invalid search command format."
            );

        searchQuery = parts[0];
        SearchRequest request = new()
        {
            SearchText = searchQuery
        };

        ParseBook(parts[1], request);
        ParseChapter(parts[2], request);
        ParseVerse(parts[3], request);
        ParseTestament(parts[4], request);
        ParseLanguage(parts[5], request);
        ParseOrder(parts[6], request);
        ParseCase(parts[7], request);

        return request;
    }

    private void ParseCase(string value, SearchRequest request)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            request.CaseSensitive = false;
            return;
        }

        switch (value)
        {
            case "mt":
                request.CaseSensitive = true;
                break;

            case "mf":
                request.CaseSensitive = false;
                break;

            default:
                throw new ArgumentException(
                    $"Invalid case-sensitivity filter: {value}"
                );
        }
    }

    private void ParseBook(string value, SearchRequest request)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        if (!value.StartsWith('b'))
            throw new ArgumentException(
                $"Invalid book filter: {value}"
            );

        if (!int.TryParse(value[1..], out int bookId))
            throw new ArgumentException(
                $"Invalid book ID: {value}"
            );

        request.BookId = bookId;
    }

    private void ParseChapter(string value, SearchRequest request)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        if (!value.StartsWith('c'))
            throw new ArgumentException(
                $"Invalid chapter filter: {value}"
            );

        string numberPart = value[1..];

        char direction = '\0';

        if (numberPart.EndsWith('j') ||
            numberPart.EndsWith('k'))
        {
            direction = numberPart[^1];
            numberPart = numberPart[..^1];
        }

        if (!int.TryParse(numberPart, out int amount))
            throw new ArgumentException(
                $"Invalid chapter value: {value}"
            );

        if (direction != '\0' && request.BookId == null)
        {
            // Relative chapter filters follow the real chapter catalogue, so
            // moving beyond a book's first/last chapter crosses book boundaries.
            var chapters = _database.GetChapters();
            int currentIndex = _database.GetChapterIndex(
                CurrentVerse.BookId,
                CurrentVerse.Chapter);

            if (currentIndex < 0 || chapters.Count == 0)
                throw new InvalidOperationException(
                    "Current chapter does not exist in the database.");

            long offset = direction == 'j' ? amount : -(long)amount;
            int destinationIndex = WrapIndex(currentIndex + offset, chapters.Count);
            var destination = chapters[destinationIndex];
            request.BookId = destination.BookId;
            request.Chapter = destination.Chapter;
            return;
        }

        // An explicit book filter keeps chapter filtering independent and
        // numeric, matching the search-filter semantics of the WPF reference.
        request.Chapter = ResolveRelativeValue(
            amount,
            direction,
            CurrentVerse.Chapter
        );
    }

    private void ParseVerse(string value, SearchRequest request)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        if (!value.StartsWith('v'))
            throw new ArgumentException(
                $"Invalid verse filter: {value}"
            );

        string numberPart = value[1..];

        char direction = '\0';

        if (numberPart.EndsWith('j') ||
            numberPart.EndsWith('k'))
        {
            direction = numberPart[^1];
            numberPart = numberPart[..^1];
        }

        if (!int.TryParse(numberPart, out int amount))
            throw new ArgumentException(
                $"Invalid verse value: {value}"
            );

        if (direction != '\0' && request.BookId == null && request.Chapter == null)
        {
            // With no explicit location filters, relative verse searches move
            // through actual verse rows, including chapter/book boundaries.
            long offset = direction == 'j' ? amount : -(long)amount;
            var destination = _database.MoveVerse(
                CurrentVerse.BookId,
                CurrentVerse.Chapter,
                CurrentVerse.VerseNumber,
                offset);

            request.BookId = destination.BookId;
            request.Chapter = destination.Chapter;
            request.Verse = destination.VerseNumber;
            return;
        }

        // Explicit book/chapter filters remain independent from the verse
        // filter, as described by the existing search syntax.
        request.Verse = ResolveRelativeValue(
            amount,
            direction,
            CurrentVerse.VerseNumber
        );
    }

    private static int ResolveRelativeValue(int amount, char direction, int currentValue)
    {
        return direction switch
        {
            '\0' => amount,
            'j' => currentValue + amount,
            'k' => currentValue - amount,
            _ => throw new ArgumentException(
                $"Invalid direction: {direction}"
            )
        };
    }

    private void ParseLanguage(string value, SearchRequest request)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            request.LanguageSpecified = false;
            return;
        }

        // `lc` searches the currently active display language. `lt` and `le`
        // explicitly select the built-in Tagalog and English translations.
        if (value == "lc")
        {
            request.LanguageSpecified = false;
            request.UseCurrentTranslation = true;
            return;
        }

        request.LanguageSpecified = true;
        request.TranslationId = value switch
        {
            "le" => EnglishTranslationId,
            "lt" => TagalogTranslationId,
            _ => throw new ArgumentException(
                $"Invalid language filter: {value}"
            )
        };
    }

    private void ParseTestament(string value, SearchRequest request)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        if (value == "to")
        {
            request.Testament = Testament.Old;
            return;
        }

        if (value == "tn")
        {
            request.Testament = Testament.New;
            return;
        }

        throw new ArgumentException(
            $"Invalid testament filter: {value}"
        );
    }

    private void ParseOrder(string value, SearchRequest request)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            request.SearchMode = SearchMode.AnyOrder;
            return;
        }

        request.SearchMode = value switch
        {
            "oa" => SearchMode.AnyOrder,
            "os" => SearchMode.StrictOrder,

            _ => throw new ArgumentException(
                $"Invalid search order: {value}"
            )
        };
    }

    // =========================================================
    // SEARCH FILTER DISPLAYS
    // =========================================================

    public IReadOnlyList<string> GetActiveSearchFilters()
    {
        int translationNumber = _database.TranslationNumber();
        SearchRequest? request = userRequest;
        SearchFilterDisplayKey key = new(
            request?.BookId,
            request?.Chapter,
            request?.Verse,
            request?.Testament,
            request?.UseCurrentTranslation ?? false,
            request?.TranslationId ?? TagalogTranslationId,
            request?.SearchMode ?? SearchMode.StrictOrder,
            request?.CaseSensitive ?? false,
            translationNumber);

        // SearchRequest is replaced while the user edits the phrase. Filter
        // labels do not depend on that phrase, so key on the fields actually
        // displayed rather than request-object identity. This keeps the same
        // chip objects across ordinary query-character updates.
        if (_activeSearchFiltersCache is not null && _activeSearchFiltersKey == key)
            return _activeSearchFiltersCache;

        List<string> filters = new(7);
        if (key.BookId.HasValue)
        {
            filters.Add(
                $"Book: {Verse.GetBookTitle(key.BookId.Value, translationNumber)}");
        }

        if (key.Chapter.HasValue)
            filters.Add($"Chapter: {key.Chapter.Value}");

        if (key.Verse.HasValue)
            filters.Add($"Verse: {key.Verse.Value}");

        if (key.Testament.HasValue)
        {
            filters.Add(key.Testament.Value == Testament.Old
                ? "Testament: Old"
                : "Testament: New");
        }

        filters.Add(key.UseCurrentTranslation
            ? $"Language: Current ({_database.TranslationName()})"
            : key.TranslationId switch
            {
                TagalogTranslationId => "Language: Tagalog",
                EnglishTranslationId => "Language: English",
                _ => "Language: Unsupported"
            });

        filters.Add(key.SearchMode switch
        {
            SearchMode.AnyOrder => "Order: Any",
            SearchMode.StrictOrder => "Order: Strict",
            _ => $"Order: {key.SearchMode}"
        });

        filters.Add(key.CaseSensitive ? "Match-case: True" : "Match-case: False");

        IReadOnlyList<string> cachedFilters = Array.AsReadOnly(filters.ToArray());
        _activeSearchFiltersKey = key;
        _activeSearchFiltersCache = cachedFilters;
        return cachedFilters;
    }

    public IReadOnlyList<AliasSuggestion> GetAliasSuggestions(string prefix)
    {
        int translationNumber = _database.TranslationNumber();
        string normalizedPrefix = prefix.Trim().ToLowerInvariant();
        var key = (normalizedPrefix, translationNumber);
        if (_aliasSuggestionCache.TryGetValue(key, out LinkedListNode<AliasSuggestionCacheEntry>? cached))
        {
            _aliasSuggestionCacheLru.Remove(cached);
            _aliasSuggestionCacheLru.AddFirst(cached);
            return cached.Value.Suggestions;
        }

        List<AliasSuggestion> suggestions = new();
        foreach (KeyValuePair<string, int> pair in _aliasCatalog.FindMatches(normalizedPrefix))
        {
            int book = pair.Value / 1_000_000;
            int chapter = (pair.Value / 1_000) % 1_000;
            int verseNumber = pair.Value % 1_000;
            string bookTitle = Verse.GetBookTitle(book, translationNumber);

            suggestions.Add(new AliasSuggestion
            {
                Alias = pair.Key,
                VerseTitle = $"{bookTitle} {chapter}:{verseNumber}"
            });
        }

        IReadOnlyList<AliasSuggestion> result = Array.AsReadOnly(suggestions.ToArray());
        var entry = new AliasSuggestionCacheEntry(key, result);
        LinkedListNode<AliasSuggestionCacheEntry> node = _aliasSuggestionCacheLru.AddFirst(entry);
        _aliasSuggestionCache.Add(key, node);

        if (_aliasSuggestionCache.Count > AliasSuggestionCacheCapacity)
        {
            LinkedListNode<AliasSuggestionCacheEntry> oldest = _aliasSuggestionCacheLru.Last!;
            _aliasSuggestionCacheLru.RemoveLast();
            _aliasSuggestionCache.Remove(oldest.Value.Key);
        }

        return result;
    }

    /// <summary>Clears display suggestions after the alias catalogue changes.</summary>
    public void InvalidateAliasSuggestionCache()
    {
        _aliasSuggestionCache.Clear();
        _aliasSuggestionCacheLru.Clear();
    }

    public string AliasForCurrentVerse()
    {
        string? alias = _aliasCatalog.FindAlias(VerseEncodedNumber());

        if (alias == null)
            return "S-Mode command: No alias found";

        return "S-Mode command: " + alias;
    }

    // =========================================================
    // VERSE NAVIGATION
    // =========================================================

    private void NextVerse(int amount = 1)
    {
        MoveVerseBy(amount);
    }

    private void PreviousVerse(int amount = 1)
    {
        MoveVerseBy(-(long)amount);
    }

    private void MoveVerseBy(long offset)
    {
        // A zero-distance command is a true no-op: it performs no database
        // retrieval, creates no wrapper, and does not add duplicate history.
        if (offset == 0)
            return;

        (int bookId, int chapter, int verseNumber) = _database.MoveVerse(
            CurrentVerse.BookId,
            CurrentVerse.Chapter,
            CurrentVerse.VerseNumber,
            offset);

        if (!SetCurrentVerseAt(bookId, chapter, verseNumber))
        {
            throw new InvalidOperationException(
                "The calculated destination verse does not exist in the database.");
        }
    }

    // =========================================================
    // CHAPTER NAVIGATION
    // =========================================================

    private void NextChapter(long amount = 1)
    {
        if (amount == 0)
            return;

        if (amount < 0)
        {
            PreviousChapter(-amount);
            return;
        }

        var chapters = _database.GetChapters();

        int index = _database.GetChapterIndex(
            CurrentVerse.BookId,
            CurrentVerse.Chapter);

        if (index == -1)
            throw new InvalidOperationException(
                "Current chapter does not exist in the database.");

        index = WrapIndex(index + amount, chapters.Count);

        var destination = chapters[index];

        var location = _database.GetClosestVerseInChapter(
            destination.BookId,
            destination.Chapter,
            CurrentVerse.VerseNumber);

        if (!SetCurrentVerseAt(location.BookId, location.Chapter, location.VerseNumber))
        {
            throw new InvalidOperationException(
                "The destination chapter does not contain a usable verse.");
        }
    }

    private void PreviousChapter(long amount = 1)
    {
        if (amount == 0)
            return;

        if (amount < 0)
        {
            NextChapter(-amount);
            return;
        }

        var chapters = _database.GetChapters();

        int index = _database.GetChapterIndex(
            CurrentVerse.BookId,
            CurrentVerse.Chapter);

        if (index == -1)
            throw new InvalidOperationException(
                "Current chapter does not exist in the database.");

        index = WrapIndex(index - amount, chapters.Count);

        var destination = chapters[index];

        var location = _database.GetClosestVerseInChapter(
            destination.BookId,
            destination.Chapter,
            CurrentVerse.VerseNumber);

        if (!SetCurrentVerseAt(location.BookId, location.Chapter, location.VerseNumber))
        {
            throw new InvalidOperationException(
                "The destination chapter does not contain a usable verse.");
        }
    }

    // =========================================================
    // BOOK NAVIGATION
    // =========================================================

    private void NextBook(long amount = 1)
    {
        if (amount == 0)
            return;

        if (amount < 0)
        {
            PreviousBook(-amount);
            return;
        }

        var books = _database.GetBookIds();

        int index = _database.GetBookIndex(CurrentVerse.BookId);

        if (index == -1)
            throw new InvalidOperationException(
                "Current book does not exist in the database.");

        index = WrapIndex(index + amount, books.Count);

        int destinationBookId = books[index];

        SetBookPosition(
            destinationBookId,
            CurrentVerse.Chapter,
            CurrentVerse.VerseNumber);
    }

    private void PreviousBook(long amount = 1)
    {
        if (amount == 0)
            return;

        if (amount < 0)
        {
            NextBook(-amount);
            return;
        }

        var books = _database.GetBookIds();

        int index = _database.GetBookIndex(CurrentVerse.BookId);

        if (index == -1)
            throw new InvalidOperationException(
                "Current book does not exist in the database.");

        index = WrapIndex(index - amount, books.Count);

        int destinationBookId = books[index];

        SetBookPosition(
            destinationBookId,
            CurrentVerse.Chapter,
            CurrentVerse.VerseNumber);
    }

    // =========================================================
    // ABSOLUTE NAVIGATION
    // =========================================================

    private void GoTo(int bookId, int chapter, int verse)
    {
        var location = _database.ResolveClosestLocation(bookId, chapter, verse);
        if (!SetCurrentVerseAt(location.BookId, location.Chapter, location.VerseNumber))
        {
            throw new InvalidOperationException(
                "The resolved destination verse does not exist in the database.");
        }
    }

    // =========================================================
    // VISITED VERSES
    // =========================================================

    private void BackInTime()
    {
        if (indexVisited <= 0)
        {
            return;
        }
        indexVisited--;
        VerseKey location = History[indexVisited];
        CurrentVerse = _database.GetVerse(
            location.BookId,
            location.Chapter,
            location.VerseNumber)
            ?? throw new InvalidOperationException(
                "A verse in navigation history no longer exists.");
    }

    private void ForwardInTime()
    {
        if (indexVisited >= History.Count - 1)
        {
            return;
        }
        indexVisited++;
        VerseKey location = History[indexVisited];
        CurrentVerse = _database.GetVerse(
            location.BookId,
            location.Chapter,
            location.VerseNumber)
            ?? throw new InvalidOperationException(
                "A verse in navigation history no longer exists.");
    }

    private void Visit(Verse verse)
    {
        var location = new VerseKey(
            verse.BookId,
            verse.Chapter,
            verse.VerseNumber);

        // Avoid duplicate entries when a command resolves to the current
        // location (for example, clamping an absolute request to this verse).
        if (indexVisited >= 0 &&
            indexVisited < History.Count &&
            History[indexVisited] == location)
        {
            return;
        }

        if (indexVisited < History.Count - 1)
        {
            History.RemoveRange(indexVisited + 1, History.Count - indexVisited - 1);
        }

        History.Add(location);
        while (History.Count > maxUndos)
        {
            History.RemoveAt(0);
            indexVisited--;
        }
        indexVisited++;
    }

    // =========================================================
    // INTERNAL HELPERS
    // =========================================================

    private void SetBookPosition(int bookId, int requestedChapter, int requestedVerse)
    {
        var location = _database.ResolveClosestLocation(
            bookId,
            requestedChapter,
            requestedVerse);

        if (!SetCurrentVerseAt(location.BookId, location.Chapter, location.VerseNumber))
        {
            throw new InvalidOperationException(
                "The resolved destination verse does not exist in the database.");
        }
    }

    private bool AliasPosition(int reference)
    {
        int book = reference / 1_000_000;
        int chapter = (reference / 1_000) % 1_000;
        int verse = reference % 1_000;

        return SetCurrentVerseAt(book, chapter, verse);
    }

    private static int WrapIndex(long index, int count)
    {
        return (int)(((index % count) + count) % count);
    }

    private void SetMarkVerse(int character)
    {
        if (markedVerses.TryGetValue(character, out VerseReference? existing) &&
            existing.BookId == CurrentVerse.BookId &&
            existing.Chapter == CurrentVerse.Chapter &&
            existing.VerseNumber == CurrentVerse.VerseNumber)
        {
            return;
        }

        markedVerses[character] = new VerseReference
        {
            BookId = CurrentVerse.BookId,
            Chapter = CurrentVerse.Chapter,
            VerseNumber = CurrentVerse.VerseNumber
        };
        unchecked { BookmarkVersion++; }
    }

    public CommandVisualState GetCommandVisualState() => validityCheck switch
    {
        EntireCommandStatus.Incomplete => CommandVisualState.Incomplete,
        EntireCommandStatus.Invalid => CommandVisualState.Invalid,
        EntireCommandStatus.Valid => CommandVisualState.Valid,
        _ => CommandVisualState.Default
    };

    public Color CommandColor()
    {
        switch (validityCheck)
        {
            case EntireCommandStatus.Incomplete:
                return Color.FromRgb(85, 200, 208);
            case EntireCommandStatus.Invalid:
                return Color.FromRgb(255, 107, 120);
            case EntireCommandStatus.Valid:
                return Color.FromRgb(142, 214, 165);
            default:
                return Color.FromRgb(197, 206, 216);
        }
    }

    private void TeleportToMarkVerse(int character)
    {
        character = character * -1;
        if (markedVerses.TryGetValue(character, out VerseReference? hopefulVerse))
        {
            if (!SetCurrentVerseAt(
                hopefulVerse.BookId,
                hopefulVerse.Chapter,
                hopefulVerse.VerseNumber))
            {
                throw new InvalidOperationException(
                    "The bookmarked verse no longer exists in the database.");
            }
        }
        else
        {
            validityCheck = EntireCommandStatus.Invalid;
        }

    }

    private void TranslationChange()
    {
        // ;x remains the dedicated English/Tagalog toggle. VerseData carries
        // both built-in strings, so no verse-content reload is required here.
        _database.ChangeTranslation();
        InvalidateAliasSuggestionCache();

        // Search results are constrained to coordinates present in the
        // displayed translation. Refresh that intersection after the toggle,
        // including when the query explicitly searches `lc` (current language).
        if (userRequest != null)
            AbsoluteSearch();
    }

}
