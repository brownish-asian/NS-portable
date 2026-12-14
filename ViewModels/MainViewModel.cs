using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using navigationshurely.data;
using navigationshurely.list;
using navigationshurely.normalinput;
using navigationshurely.normalmodels;

namespace navigationshurely.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private const double MaxVerseFontSize = 90;
    private const double MinVerseFontSize = 30;
    private const double MaxManualVerseFontSize = 150;
    private const double VerseFontSizeStep = 2;

    private static readonly Typeface VerseTypeface =
        new("Arial", FontStyle.Normal, FontWeight.Bold);

    // Match the WPF Classic search highlights: Query -> command buffer,
    // Filter -> filter strip, Choice -> result list.
    private static readonly IBrush NormalBufferBorderBrush = Brushes.Transparent;
    private static readonly IBrush NormalRightListBorderBrush = Brushes.Transparent;
    private static readonly IBrush NormalBottomListBorderBrush = Brushes.Transparent;
    private static readonly IBrush SearchAccentBrush = Brushes.Yellow;

    private static readonly string[] BackgroundAssetNames =
    [
        "dbw02.jpg",
        "dbw04.jpg",
        "dbw08.jpg",
        "dbw16.jpg",
        "dbw17.jpg",
        "dbw59.jpg"
    ];

    private readonly Dictionary<string, Bitmap> _backgroundCache = new();
    private int _backgroundIndex = Array.IndexOf(BackgroundAssetNames, "dbw59.jpg");

    private double lastMeasuredVerseWidth;
    private double lastMeasuredVerseHeight;
    private string lastMeasuredVerseText = "";

    private readonly InputHandler _inputHandler;
    private readonly BibleDatabase _database;
    private readonly AliasCatalogue _aliasCatalogue;
    private readonly Navigator _navigator;
    private readonly Linguist _linguist;
    private readonly Manager _manager;

    [ObservableProperty]
    private string _titleText = "";

    [ObservableProperty]
    private string _translationText = "";

    [ObservableProperty]
    private string _verseText = "";

    [ObservableProperty]
    private IImage? _backgroundImage;

    [ObservableProperty]
    private string _modeText = "";

    [ObservableProperty]
    private string _bufferText = "";

    [ObservableProperty]
    private bool _isClassicTheme = true;

    [ObservableProperty]
    private double _verseSize = 90;

    [ObservableProperty]
    private double _verseHeight = 800;

    [ObservableProperty]
    private double _verseWidth = 1728;

    [ObservableProperty]
    private double _verseFontSizeAdjustment = 0;

    [ObservableProperty]
    private ObservableCollection<object?> _rightList = new ObservableCollection<object?>();

    [ObservableProperty]
    private bool _rightListIsVisible;

    [ObservableProperty]
    private ObservableCollection<object?> _bottomList = new ObservableCollection<object?>();

    [ObservableProperty]
    private bool _bottomListIsVisible;

    [ObservableProperty]
    private bool _refreshSearchBoxIsVisible;

    [ObservableProperty]
    private IBrush _bufferBoxBorderBrush = NormalBufferBorderBrush;

    [ObservableProperty]
    private IBrush _rightListBorderBrush = NormalRightListBorderBrush;

    [ObservableProperty]
    private IBrush _bottomListBorderBrush = NormalBottomListBorderBrush;

    [ObservableProperty]
    private string _searchSummaryText = string.Empty;

    [ObservableProperty]
    private bool _searchSummaryIsVisible;

    [ObservableProperty]
    private bool _hintsAreVisible = true;

    [ObservableProperty]
    private string _hintTextOne = "[space];f for help";

    [ObservableProperty]
    private string _hintTextTwo = "[space];e to toggle UI";

    private bool _globalUiVisible = true;
    private bool _searchUiRequestedVisible;
    private bool _enterVisible;
    private State? _lastRenderedListState;
    private bool _lastRenderedRightListVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIncomplete))]
    [NotifyPropertyChangedFor(nameof(IsInvalid))]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    [NotifyPropertyChangedFor(nameof(IsValidSubtle))]
    private CommandVisualState _bufferState = CommandVisualState.Default;

    public bool IsIncomplete => BufferState == CommandVisualState.Incomplete;
    public bool IsInvalid => BufferState == CommandVisualState.Invalid;
    public bool IsValid => BufferState == CommandVisualState.Valid;
    public bool IsValidSubtle => BufferState == CommandVisualState.ValidSubtle;

    // The view listens for this after keyboard-driven result movement so it
    // can scroll the selected result into view without coupling the VM to UI.
    public event Action<Verse?>? SearchSelectionChanged;
    public event Action? HelpRequested;
    public event Action<string>? CopyTextRequested;
    public event Action? ExitRequested;

    public MainViewModel()
    {
        _aliasCatalogue = new AliasCatalogue();
        _inputHandler = new InputHandler();
        _linguist = new Linguist(_aliasCatalogue);
        _database = BibleDatabase.Master(1);
        _navigator = new Navigator(_database, new Dictionary<int, VerseReference>(), 1, 1, 1, _aliasCatalogue);
        _manager = new Manager(_linguist, _navigator, _database);

        _manager.ListChanged += ListUpdate;
        _navigator.DisplaySearchResults += OnSearchResultsDisplayed;
        _navigator.UserScrolledSomewhere += OnUserScrolledSomewhere;
        _navigator.SearchUiVisibilityChanged += OnGlobalUiVisibilityChanged;
        _navigator.HelpRequested += () => HelpRequested?.Invoke();
        _navigator.CopyVerseText += () => CopyTextRequested?.Invoke(_navigator.CurrentVerse.Text);
        _navigator.CopyVerseName += () => CopyTextRequested?.Invoke(_navigator.CurrentVerse.ToString());
        _navigator.CopyBothTitleAndText += () => CopyTextRequested?.Invoke(
            $"{_navigator.CurrentVerse}{Environment.NewLine}{_navigator.CurrentVerse.Text}");
        _navigator.ChangeBackgroundPlease += OnChangeBackgroundPlease;

        _linguist.SearchUiVisibilityChanged += OnSearchUiVisibilityChanged;
        _linguist.PressEnterVisibilityChanged += OnPressEnterVisibilityChanged;
        _linguist.QuitRequested += () => ExitRequested?.Invoke();

        SetBackgroundImage();
    }

    public void HandleKeyPress(KeyEventArgs e)
    {
        char input = _inputHandler.ProcessKey(e);

        // InputHandler uses NUL for keys that have no command representation.
        // Never feed that sentinel into Query/Choice mode as searchable text.
        if (input == '\0')
            return;

        HandleInputCharacter(input);
    }

    private void HandleInputCharacter(char input)
    {
        EntireCommandStatus status = _linguist.Feed(input);

        BufferState = _linguist.GetCommandVisualState(IsClassicTheme);
        if (status == EntireCommandStatus.Valid)
        {
            Command? command = _linguist.TakeCommand();
            if (command != null)
                _navigator.ProcessCommand(command);
        }

        InterfaceUpdate();
    }

    public void Introduction()
    {
      InterfaceUpdate();
    }

    private void InterfaceUpdate()
    {
        Verse currentVerse = _navigator.CurrentVerse;
        TitleText = currentVerse.ToString();
        VerseText = currentVerse.Text;
        TranslationText = _database.TranslationName().ToUpper();
        ModeText = _linguist.ModeString();
        BufferText = _linguist.CurrentCommandInfo();
        BufferState = _linguist.GetCommandVisualState(IsClassicTheme);

        AdjustVerseFontSize();
        _manager.UpdateList();
        UpdateSearchVisualState();
    }


    private void ListUpdate()
    {
        State currentState = _linguist.getState();
        bool wasRightListVisible = _lastRenderedRightListVisible;

        RightList = _manager.Items;
        RightListIsVisible = _manager.Visibility;
        BottomList = _manager.BottomItems;
        BottomListIsVisible = _manager.BottomVisibility;
        UpdateSearchVisualState();

        // Choice results are inserted only after the user tabs into that view.
        // Scroll once when the panel first appears (or is made visible again),
        // while individual j/k/G movements are handled by Navigator's event.
        bool choicePanelJustBecameVisible =
            _searchUiRequestedVisible &&
            currentState == State.Choice &&
            _linguist.SearchResultsAvailable &&
            RightListIsVisible &&
            (_lastRenderedListState != State.Choice || !wasRightListVisible);

        _lastRenderedListState = currentState;
        _lastRenderedRightListVisible = RightListIsVisible;

        if (choicePanelJustBecameVisible)
            OnUserScrolledSomewhere();
    }

    private void OnGlobalUiVisibilityChanged(bool visible)
    {
        _globalUiVisible = visible;
        UpdateSearchHintsAndPromptVisibility();
        UpdateSearchVisualState();
    }

    private void OnSearchUiVisibilityChanged(bool visible)
    {
        _searchUiRequestedVisible = visible;

        // A new search session must not show the previous session's count.
        if (visible)
            SearchSummaryText = string.Empty;

        UpdateSearchHintsAndPromptVisibility();
        UpdateSearchVisualState();
    }

    private void OnPressEnterVisibilityChanged(bool visible)
    {
        _enterVisible = visible;
        UpdateSearchHintsAndPromptVisibility();
    }

    private void OnChangeBackgroundPlease(Direct direction)
    {
        int offset = direction == Direct.Up ? 1 : -1;
        _backgroundIndex = (_backgroundIndex + offset + BackgroundAssetNames.Length)
            % BackgroundAssetNames.Length;
        SetBackgroundImage();
    }

    private void SetBackgroundImage()
    {
        string assetName = BackgroundAssetNames[_backgroundIndex];

        if (!_backgroundCache.TryGetValue(assetName, out Bitmap? bitmap))
        {
            Uri assetUri = new($"avares://navigationshurely/Assets/{assetName}");
            using var stream = AssetLoader.Open(assetUri);
            bitmap = new Bitmap(stream);
            _backgroundCache.Add(assetName, bitmap);
        }

        BackgroundImage = bitmap;
    }

    public void ReleaseResources()
    {
        foreach (Bitmap bitmap in _backgroundCache.Values)
            bitmap.Dispose();

        _backgroundCache.Clear();
        BackgroundImage = null;
    }

    private void UpdateSearchHintsAndPromptVisibility()
    {
        // This mirrors the WPF visibility expression:
        // Global UI && Search UI requested && parser says the draft can submit.
        RefreshSearchBoxIsVisible =
            _globalUiVisible && _searchUiRequestedVisible && _enterVisible;
        SearchSummaryIsVisible =
            _globalUiVisible && _searchUiRequestedVisible &&
            !string.IsNullOrWhiteSpace(SearchSummaryText);
        HintsAreVisible = _globalUiVisible;

        if (_searchUiRequestedVisible)
        {
            HintTextOne = "Press '/' again to exit Search Mode";
            HintTextTwo = string.Empty;
        }
        else
        {
            HintTextOne = "[space];f for help";
            HintTextTwo = "[space];e to toggle UI";
        }
    }

    private void OnSearchResultsDisplayed(State state)
    {
        // Tell Linguist whether a usable search result collection exists.
        var results = _navigator.LocatedVerses();
        _linguist.SetSearchResultsAvailable(results.Count > 0);

        string query = _navigator.ActualSearchQuery();
        SearchSummaryText = results.Count switch
        {
            0 => $"\"{query}\" : No results found",
            1 => $"\"{query}\" : 1 result found",
            _ => $"\"{query}\" : {results.Count} results found"
        };
        SearchSummaryIsVisible = _globalUiVisible && _searchUiRequestedVisible;

        _manager.UpdateList();
        UpdateSearchVisualState();
    }

    private void OnUserScrolledSomewhere()
    {
        var results = _navigator.LocatedVerses();
        int selectedIndex = _navigator.SelectedSearchIndex();

        Verse? selectedVerse = selectedIndex >= 0 && selectedIndex < results.Count
            ? results[selectedIndex]
            : null;

        SearchSelectionChanged?.Invoke(selectedVerse);
    }

    private void UpdateSearchVisualState()
    {
        BufferBoxBorderBrush = NormalBufferBorderBrush;
        RightListBorderBrush = NormalRightListBorderBrush;
        BottomListBorderBrush = NormalBottomListBorderBrush;

        if (!_globalUiVisible || !_searchUiRequestedVisible)
            return;

        State state = _linguist.getState();
        switch (state)
        {
            case State.Query:
                // Requested accent: a yellow outline around the query box.
                BufferBoxBorderBrush = SearchAccentBrush;
                break;

            case State.Filter:
                if (BottomListIsVisible && BottomList.Count > 0)
                    BottomListBorderBrush = SearchAccentBrush;
                break;

            case State.Choice:
                if (_linguist.SearchResultsAvailable &&
                    RightListIsVisible && RightList.Count > 0)
                {
                    RightListBorderBrush = SearchAccentBrush;
                }
                break;
        }
    }

    public void HandleRightListItemClick(object? item)
    {
        switch (item)
        {
            case Verse clickedVerse:
                _navigator.SetCurrentVerse(clickedVerse);
                InterfaceUpdate();
                break;

            case BookNameEntry clickedBook:
                _linguist.ClearSuggestionInput();
                _navigator.ProcessCommand(new Command
                {
                    Mode = State.B,
                    Quantity = clickedBook.BookId,
                    Direction = Direct.Absolute
                });
                InterfaceUpdate();
                break;

            case QuantifierEntry clickedQuantifier:
                EntireCommandStatus status = _linguist.Feed(clickedQuantifier.Char);

                if (status == EntireCommandStatus.Valid)
                {
                    Command? command = _linguist.TakeCommand();
                    if (command is not null)
                        _navigator.ProcessCommand(command);
                }

                InterfaceUpdate();
                break;

            case AliasSuggestion clickedAlias:
                if (_navigator.SetCurrentVerseByAlias(clickedAlias.Alias))
                {
                    _linguist.ClearSuggestionInput();
                    InterfaceUpdate();
                }
                break;

            // Mark entries are displayed here as a reference, as in the WPF list.
            case MarkEntry:
                break;
        }
    }

    public void HandleBottomListItemClick(object? item)
    {
        switch (item)
        {
            case MovementEnderEntry movementEnder:
                HandleInputCharacter(movementEnder.Character);
                break;

            case string filterLabel:
                if (_linguist.RemoveSearchFilter(filterLabel))
                {
                    Command? refreshCommand = _linguist.TakeCommand();
                    if (refreshCommand is not null)
                        _navigator.ProcessCommand(refreshCommand);

                    InterfaceUpdate();
                }
                break;
        }
    }

    private void AdjustVerseFontSize(bool force = false)
    {
        if (string.IsNullOrWhiteSpace(VerseText))
            return;

        if (VerseWidth <= 0 || VerseHeight <= 0)
            return;

        if (!force &&
            VerseText == lastMeasuredVerseText &&
            VerseWidth == lastMeasuredVerseWidth &&
            VerseHeight == lastMeasuredVerseHeight)
        {
            return;
        }

        double low = MinVerseFontSize;
        double high = MaxVerseFontSize;

        while (high - low > 1)
        {
            double middle = (low + high) / 2;

            // Measure wrapped text height in memory without touching the UI control
            var formatted = new FormattedText(
                VerseText,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                VerseTypeface,
                middle,
                Brushes.White)
            {
                MaxTextWidth = VerseWidth
            };

            if (formatted.Height <= VerseHeight)
                low = middle;
            else
                high = middle;
        }

        // Assign to the generated PascalCase property ONCE -> updates UI cleanly
        VerseSize = Math.Clamp(
            low + VerseFontSizeAdjustment,
            MinVerseFontSize,
            MaxManualVerseFontSize);

        lastMeasuredVerseText = VerseText;
        lastMeasuredVerseWidth = VerseWidth;
        lastMeasuredVerseHeight = VerseHeight;
    }
}
