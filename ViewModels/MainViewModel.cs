using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using navigationshurely.data;
using navigationshurely.list;
using navigationshurely.normalinput;
using navigationshurely.normalmodels;
using navigationshurely.persistence;
using navigationshurely.profiling;
using navigationshurely.terminal;
using navigationshurely.security;
using navigationshurely.keyboard;
using navigationshurely.click;

namespace navigationshurely.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private const double MaxVerseFontSize = 90;
    private const double MinVerseFontSize = 30;
    private const double MaxManualVerseFontSize = 150;
    private const double MinManualVerseFontSize = 5;
    private const double VerseFontSizeStep = 2;
    private const int VerseMeasurementCacheCapacity = 48;
    private const long BackgroundBitmapCacheBudgetBytes = 32L * 1024 * 1024;

    private readonly record struct VerseMeasurementKey(
        string Text,
        double Width,
        double Height,
        string CultureName);

    private sealed record VerseMeasurementEntry(VerseMeasurementKey Key, double FontSize);

    private sealed record BackgroundCacheEntry(string Key, Bitmap Bitmap, long EstimatedBytes);

    private readonly record struct GuidedVersePositionKey(
        int BookId,
        int Chapter,
        int VerseNumber,
        int TranslationNumber);

    private static readonly Typeface VerseTypeface =
        new("Arial", FontStyle.Normal, FontWeight.Bold);

    // The WPF reference uses independent palettes for the Classic search
    // highlights and the Guided HUD. Keep those roles separate here too.
    private static readonly IBrush NormalBufferBorderBrush = new SolidColorBrush(Color.Parse("#20FFFFFF"));
    private static readonly IBrush NormalRightListBorderBrush = Brushes.Transparent;
    private static readonly IBrush NormalBottomListBorderBrush = Brushes.Transparent;
    private static readonly IBrush ClassicBufferAccentBrush = new SolidColorBrush(Color.Parse("#FFE5B94F"));
    private static readonly IBrush SearchListAccentBrush = new SolidColorBrush(Color.Parse("#FFEEFF36"));

    private static readonly IBrush HudBackground = new SolidColorBrush(Color.Parse("#55071320"));
    private static readonly IBrush HudBorder = new SolidColorBrush(Color.Parse("#FF68788C"));
    private static readonly IBrush HudAccent = new SolidColorBrush(Color.Parse("#FFE5B94F"));
    private static readonly IBrush HudForeground = Brushes.Black;
    private static readonly IBrush HudNormalReferenceBorder = HudBorder;
    private static readonly IBrush HudSearchBackground = new SolidColorBrush(Color.Parse("#D915202B"));
    private static readonly IBrush HudSearchForeground = new SolidColorBrush(Color.Parse("#FFF3F6FA"));
    private static readonly IBrush HudSearchBorder = new SolidColorBrush(Color.Parse("#806C8798"));
    private static readonly IBrush HudSearchAccent = new SolidColorBrush(Color.Parse("#FF83AEB5"));

    // Command-state fills are a fixed palette. Share the brush instances rather
    // than parsing the same hex values and allocating new brushes per refresh.
    private static readonly IBrush CommandIncompleteBrush = new SolidColorBrush(Color.Parse("#FF55C8D0"));
    private static readonly IBrush CommandInvalidBrush = new SolidColorBrush(Color.Parse("#FFFF6B78"));
    private static readonly IBrush CommandValidBrush = new SolidColorBrush(Color.Parse("#FF8ED6A5"));
    private static readonly IBrush CommandValidSubtleBrush = new SolidColorBrush(Color.Parse("#55071320"));
    private static readonly IBrush CommandDefaultBrush = new SolidColorBrush(Color.Parse("#FFC5CED8"));

    private static readonly string[] BackgroundAssetNames =
    [
        "dbw02.jpg",
        "dbw04.jpg",
        "dbw08.jpg",
        "dbw16.jpg",
        "dbw17.jpg",
        "dbw59.jpg"
    ];

    // The active background is pinned. Other decoded backgrounds are retained
    // only while the estimated decoded-memory budget allows it.
    private readonly Dictionary<string, LinkedListNode<BackgroundCacheEntry>> _backgroundCache = new();
    private readonly LinkedList<BackgroundCacheEntry> _backgroundCacheLru = new();
    private long _backgroundCacheBytes;
    private string? _activeBackgroundCacheKey;

    // A small bounded cache stores exact binary-search fit results. The text
    // and layout dimensions remain part of the key, so a hit is never an
    // approximation and cannot cause a verse to clip at another size.
    private readonly Dictionary<VerseMeasurementKey, LinkedListNode<VerseMeasurementEntry>> _verseMeasurementCache = new();
    private readonly LinkedList<VerseMeasurementEntry> _verseMeasurementLru = new();

    private readonly Dictionary<(ActionId ActionId, Context Context), string> _shortcutLabelCache = new();
    private readonly SettingsGuy _settingsGuy;
    private readonly AppSettings _appSettings;
    private const int InstantSearchDebounceMilliseconds = 220;
    private const int NavigationSettingsSaveDelayMilliseconds = 300;

    private readonly DispatcherTimer _instantSearchTimer = new();
    private readonly DispatcherTimer _navigationSettingsSaveTimer = new();
    private string? _pendingInstantSearchDraft;
    private bool _instantSearchEnabled;
    private bool _scrollWheelNavigationEnabled;
    private bool _automaticVerseFittingEnabled = true;
    private int _scrollSpeed = 1;
    private string? _lastInstantSearchDraft;
    private readonly AdminSecurityService _adminSecurityService;
    private bool _adminUnlockAcceptedForCurrentCommand;
    private int _backgroundIndex = Array.IndexOf(BackgroundAssetNames, "dbw59.jpg");
    private bool _optionsVisible = true;

    private Verse? _lastDisplayedVerse;
    private int _lastDisplayedTranslationNumber = int.MinValue;
    private double _lastFittedBaseVerseFontSize = MaxVerseFontSize;
    private bool _verseAliasNeedsRefresh = true;
    private GuidedVersePositionKey? _lastGuidedVersePosition;
    private VerseMeasurementKey? _lastAppliedVerseMeasurementKey;
    private State? _lastSemicolonCommandState;

    private readonly InputHandler _inputHandler;
    private readonly BibleDatabase _database;
    private readonly AliasCatalogue _aliasCatalogue;
    private readonly Navigator _navigator;
    private readonly Linguist _linguist;
    private readonly Manager _manager;
    private readonly ProfileManager _profileManager;
    private readonly MapService _keyboardMapService;
    private readonly KeyboardCommandService _keyboardCommandService;
    private readonly ClickConfigurationManager _clickConfigurationManager;
    private readonly Resolver _keyboardResolver;
    private readonly object _settingsSaveSync = new();
    private readonly SemaphoreSlim _settingsWriteGate = new(1, 1);
    private CancellationTokenSource? _queuedNavigationSaveCts;
    private long _settingsSaveGeneration;
    private int _lastCapturedBookmarkVersion = -1;
    private bool _interfaceUpdatePending;
    private bool _pendingNavigatorCommandProcessed;
    private bool _resourcesReleased;
    private readonly record struct KeyboardInstructionKey(
        Context Context,
        State State,
        bool SearchVisible,
        bool NavigationHintsVisible,
        bool GlobalUiVisible,
        Map ActiveMap);
    private KeyboardInstructionKey? _lastKeyboardInstructionKey;

    [ObservableProperty]
    private string _titleText = "";

    [ObservableProperty]
    private string _translationText = "";

    [ObservableProperty]
    private string _aliasText = "S-Mode command: No alias found";

    [ObservableProperty]
    private string _verseText = "";

    [ObservableProperty]
    private IImage? _backgroundImage;

    [ObservableProperty]
    private string _modeText = "";

    [ObservableProperty]
    private string _bufferText = "";

    // WPF's first-run preference is Guided. ;0 flips this flag through the
    // Navigator's InterfaceChange event, while the parser uses it to choose
    // the Classic vs Guided valid-command colour.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGuidedLayout))]
    [NotifyPropertyChangedFor(nameof(GuidedHudIsVisible))]
    [NotifyPropertyChangedFor(nameof(GuidedHudSurfaceIsVisible))]
    [NotifyPropertyChangedFor(nameof(ClassicUiIsVisible))]
    [NotifyPropertyChangedFor(nameof(ModeBoxIsVisible))]
    [NotifyPropertyChangedFor(nameof(BufferBoxIsVisible))]
    [NotifyPropertyChangedFor(nameof(GuidedSearchPanelIsVisible))]
    [NotifyPropertyChangedFor(nameof(GuidedSearchSurfaceIsVisible))]
    [NotifyPropertyChangedFor(nameof(SemicolonCommandIsVisible))]
    private bool _isClassicLayout = false;

    public bool IsGuidedLayout => !IsClassicLayout;
    public bool GuidedHudIsVisible => IsGuidedLayout && GlobalUiVisible;
    public bool ClassicUiIsVisible => IsClassicLayout && GlobalUiVisible;
    public bool GuidedSearchPanelIsVisible => IsGuidedLayout && GlobalUiVisible && SearchUiRequestedVisible;
    public bool SemicolonCommandIsVisible => GuidedHudIsVisible && _linguist.getState() == State.S;

    // Profile visibility is layered over the app's live mode/search visibility.
    // The profile never forces a search list or HUD on when its owning feature is idle.
    public bool TitleBoxIsVisible => IsLayoutEditing || IsProfileVisible(UserInterface.TitleBox);
    public bool TranslationBoxIsVisible => IsLayoutEditing || IsProfileVisible(UserInterface.TranslationBox);
    public bool VerseBoxIsVisible => IsLayoutEditing || IsProfileVisible(UserInterface.VerseBox);
    public bool ModeBoxIsVisible => IsLayoutEditing || (ClassicUiIsVisible && IsProfileVisible(UserInterface.ModeBox));
    public bool RightListSurfaceIsVisible => IsLayoutEditing || (RightListIsVisible && IsProfileVisible(UserInterface.RightList));
    public bool FrequencyBoxIsVisible => IsLayoutEditing || (SearchSummaryIsVisible && IsProfileVisible(UserInterface.FrequencyBox));
    public bool AliasBoxIsVisible => IsLayoutEditing || (GlobalUiVisible && IsProfileVisible(UserInterface.AliasBox));
    public bool HintBoxIsVisible => IsLayoutEditing || (HintsAreVisible && IsProfileVisible(UserInterface.HintBox));
    public bool BottomListSurfaceIsVisible => IsLayoutEditing || (BottomListIsVisible && IsProfileVisible(UserInterface.BottomList));
    public bool GuidedSearchSurfaceIsVisible => IsLayoutEditing || (GuidedSearchPanelIsVisible && IsProfileVisible(UserInterface.GuidedSearchBox));
    public bool BufferBoxIsVisible => IsLayoutEditing || (ClassicUiIsVisible && IsProfileVisible(UserInterface.BufferBox));
    public bool GuidedHudSurfaceIsVisible => IsLayoutEditing || (GuidedHudIsVisible && IsProfileVisible(UserInterface.GuidedHud));

    private bool IsProfileVisible(UserInterface control) => _profileManager.CurrentProfile.GetControlConfig(control).IsVisible;

    [ObservableProperty]
    private double _verseSize = 90;

    [ObservableProperty]
    private double _verseHeight = 800;

    [ObservableProperty]
    private double _verseWidth = 1728;

    [ObservableProperty]
    private double _verseFontSizeAdjustment = 0;

    [ObservableProperty]
    private IReadOnlyList<object?> _rightList = Array.Empty<object?>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RightListSurfaceIsVisible))]
    private bool _rightListIsVisible;

    [ObservableProperty]
    private ObservableCollection<object?> _bottomList = new ObservableCollection<object?>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BottomListSurfaceIsVisible))]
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
    private IBrush _rightListBackgroundBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _rightListForegroundBrush = Brushes.White;

    [ObservableProperty]
    private IBrush _rightListAccentBrush = new SolidColorBrush(Color.Parse("#FFEEFF36"));

    [ObservableProperty]
    private IBrush _bottomListBackgroundBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _bottomListForegroundBrush = Brushes.White;

    [ObservableProperty]
    private IBrush _bottomListAccentBrush = new SolidColorBrush(Color.Parse("#FFEEFF36"));

    [ObservableProperty]
    private IBrush _bufferBoxBackgroundBrush = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _bufferBoxForegroundBrush = Brushes.Black;

    [ObservableProperty]
    private IBrush _bufferBoxAccentBrush = new SolidColorBrush(Color.Parse("#FFE5B94F"));

    private IBrush _rightListDefaultBorderBrush = NormalRightListBorderBrush;
    private IBrush _bottomListDefaultBorderBrush = NormalBottomListBorderBrush;
    private IBrush _bufferBoxDefaultBorderBrush = NormalBufferBorderBrush;
    private IBrush _guidedSearchDefaultBorderBrush = HudSearchBorder;

    // Guided HUD palette and parser-driven fills. These mirror the WPF
    // profile's factory colours; the geometry itself is intentionally fixed
    // in AXAML for this cross-platform rebuild stage.
    [ObservableProperty]
    private IBrush _guidedHudBackgroundBrush = HudBackground;

    [ObservableProperty]
    private IBrush _guidedHudBorderBrush = HudBorder;

    [ObservableProperty]
    private IBrush _guidedHudAccentBrush = HudAccent;

    [ObservableProperty]
    private IBrush _guidedHudForegroundBrush = HudForeground;

    [ObservableProperty]
    private IBrush _guidedCommandBackgroundBrush = new SolidColorBrush(Color.Parse("#FFC5CED8"));

    [ObservableProperty]
    private IBrush _bookModeBackgroundBrush = HudBackground;

    [ObservableProperty]
    private IBrush _chapterModeBackgroundBrush = HudBackground;

    [ObservableProperty]
    private IBrush _verseModeBackgroundBrush = HudBackground;

    [ObservableProperty]
    private IBrush _semicolonCommandBackgroundBrush = HudBackground;

    [ObservableProperty]
    private IBrush _bookReferenceBorderBrush = HudNormalReferenceBorder;

    [ObservableProperty]
    private IBrush _chapterReferenceBorderBrush = HudNormalReferenceBorder;

    [ObservableProperty]
    private IBrush _verseReferenceBorderBrush = HudNormalReferenceBorder;

    [ObservableProperty]
    private IBrush _guidedSearchBackgroundBrush = HudSearchBackground;

    [ObservableProperty]
    private IBrush _guidedSearchForegroundBrush = HudSearchForeground;

    [ObservableProperty]
    private IBrush _guidedSearchBorderBrush = HudSearchBorder;

    [ObservableProperty]
    private IBrush _guidedSearchAccentBrush = HudSearchAccent;

    [ObservableProperty]
    private string _bookModeText = string.Empty;

    [ObservableProperty]
    private string _chapterModeText = string.Empty;

    [ObservableProperty]
    private string _verseModeText = string.Empty;

    [ObservableProperty]
    private string _semicolonCommandText = string.Empty;

    [ObservableProperty]
    private string _guidedBookText = string.Empty;

    [ObservableProperty]
    private string _guidedChapterText = string.Empty;

    [ObservableProperty]
    private string _guidedVerseText = string.Empty;

    [ObservableProperty]
    private string _guidedSearchText = string.Empty;

    [ObservableProperty]
    private string _searchSummaryText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FrequencyBoxIsVisible))]
    private bool _searchSummaryIsVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HintBoxIsVisible))]
    private bool _hintsAreVisible = true;

    [ObservableProperty]
    private string _hintTextOne = string.Empty;

    [ObservableProperty]
    private string _searchRefreshPromptText = string.Empty;

    [ObservableProperty]
    private bool _isLayoutEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HintBoxIsVisible))]
    [NotifyPropertyChangedFor(nameof(GuidedHudIsVisible))]
    [NotifyPropertyChangedFor(nameof(GuidedHudSurfaceIsVisible))]
    [NotifyPropertyChangedFor(nameof(ClassicUiIsVisible))]
    [NotifyPropertyChangedFor(nameof(ModeBoxIsVisible))]
    [NotifyPropertyChangedFor(nameof(BufferBoxIsVisible))]
    [NotifyPropertyChangedFor(nameof(AliasBoxIsVisible))]
    [NotifyPropertyChangedFor(nameof(GuidedSearchPanelIsVisible))]
    [NotifyPropertyChangedFor(nameof(GuidedSearchSurfaceIsVisible))]
    [NotifyPropertyChangedFor(nameof(SemicolonCommandIsVisible))]
    private bool _globalUiVisible = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GuidedSearchPanelIsVisible))]
    [NotifyPropertyChangedFor(nameof(GuidedSearchSurfaceIsVisible))]
    private bool _searchUiRequestedVisible;

    private bool _enterVisible;
    private State? _lastRenderedListState;
    private bool _lastRenderedRightListVisible;
    private bool _hasRenderedListSurfaceState;
    private bool _lastRenderedRightListSurfaceVisible;
    private bool _lastRenderedBottomListSurfaceVisible;
    private string _lastRenderedRightListItemTypes = string.Empty;
    private string _lastRenderedBottomListItemTypes = string.Empty;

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

    // The view listens for the selected index and result version after
    // keyboard-driven movement. This avoids scanning the entire Items source
    // merely to decide whether a selected item still belongs to the list.
    public event Action<int, long>? SearchSelectionChanged;
    public event Action? HelpRequested;
    public event Action<string>? CopyTextRequested;
    public event Action? ExitRequested;
    public event Action? AdminTerminalOpenRequested;
    public event Action? ProfileChanged;
    public event Action<State>? NavigationAnimationRequested;
    public event Action<string, bool, bool, State>? ListSurfaceStateChanged;

    public MainViewModel()
    {
        _instantSearchTimer.Interval = TimeSpan.FromMilliseconds(InstantSearchDebounceMilliseconds);
        _instantSearchTimer.Tick += OnInstantSearchTimerTick;
        _navigationSettingsSaveTimer.Interval = TimeSpan.FromMilliseconds(NavigationSettingsSaveDelayMilliseconds);
        _navigationSettingsSaveTimer.Tick += OnNavigationSettingsSaveTimerTick;

        _settingsGuy = new SettingsGuy();
        AppSettings savedSettings = _settingsGuy.loAd();
        _appSettings = savedSettings;
        _instantSearchEnabled = savedSettings.InstantSearchEnabled;
        _scrollWheelNavigationEnabled = savedSettings.ScrollWheelNavigationEnabled;
        _scrollSpeed = Math.Clamp(savedSettings.ScrollSpeed, 1, 20);
        _automaticVerseFittingEnabled = savedSettings.AutomaticVerseFittingEnabled;
        VerseSize = Math.Clamp(
            double.IsFinite(savedSettings.LastManualVerseFontSize) ? savedSettings.LastManualVerseFontSize : MaxVerseFontSize,
            MinManualVerseFontSize,
            MaxManualVerseFontSize);
        VerseFontSizeAdjustment = Math.Clamp(
            double.IsFinite(savedSettings.VerseFontSizeAdjustment) ? savedSettings.VerseFontSizeAdjustment : 0,
            MinVerseFontSize - MaxVerseFontSize,
            MaxManualVerseFontSize - MinVerseFontSize);
        _appSettings.ScrollSpeed = _scrollSpeed;

        // Terminal storage is independent of Bible preferences. The profile store
        // owns its own atomic snapshot so shell files cannot corrupt settings.json.
        _profileManager = new ProfileManager(new Librarian("home"));
        _profileManager.Librarian.ProfileChanged += OnTerminalProfileChanged;
        _clickConfigurationManager = new ClickConfigurationManager(_profileManager.Librarian);
        _clickConfigurationManager.ConfigurationChanged += OnClickConfigurationChanged;

        _backgroundIndex = FindBackgroundIndex(savedSettings.LastBackgroundAssetName);
        IsClassicLayout = savedSettings.LastPreferredLayout == 1;
        _optionsVisible = savedSettings.LastOptionsHint;

        _aliasCatalogue = new AliasCatalogue(savedSettings.AliasOverrides);
        _keyboardMapService = new MapService();
        _keyboardCommandService = new KeyboardCommandService(_profileManager.Librarian, _keyboardMapService);
        _keyboardResolver = new Resolver();
        _linguist = new Linguist(_aliasCatalogue, _keyboardMapService.Catalog);
        _inputHandler = new InputHandler(_linguist);
        _database = BibleDatabase.Master(savedSettings.LastTranslationNumber);

        Dictionary<int, VerseReference> savedMarks = RestoreValidBookmarks(savedSettings.LastMarks);
        _navigator = new Navigator(
            _database,
            savedMarks,
            savedSettings.LastBookNumber,
            savedSettings.LastChapterNumber,
            savedSettings.LastVerseNumber,
            _aliasCatalogue);
        string currentUserIdentity = CurrentUserIdentityProvider.GetCurrentIdentity();
        _adminSecurityService = new AdminSecurityService(
            _appSettings,
            currentUserIdentity,
            PersistAdminSecuritySettings);

        // Preserve an existing WPF verification on Windows, but only when its
        // stored SID exactly matches the current account. The grant is copied
        // into this build's separate Avalonia settings file; the WPF file stays
        // untouched. macOS/Linux users establish their own per-user grant.
        if (string.IsNullOrWhiteSpace(_appSettings.AdminVerifiedUserIdentity) &&
            LegacyWindowsGrantImporter.TryReadMatchingGrant(
                currentUserIdentity,
                out string importedIdentity))
        {
            _appSettings.AdminVerifiedUserIdentity = importedIdentity;
            try
            {
                PersistAdminSecuritySettings();
            }
            catch (Exception ex)
            {
                _appSettings.AdminVerifiedUserIdentity = string.Empty;
                Debug.WriteLine($"Legacy WPF admin verification could not be migrated: {ex}");
            }
        }
        _manager = new Manager(
            _linguist,
            _navigator,
            _database,
            _keyboardMapService,
            _optionsVisible,
            IsGuidedLayout);

        _manager.ListChanged += ListUpdate;
        _keyboardMapService.ActiveMapChanged += OnKeyboardMapChanged;
        _navigator.DisplaySearchResults += OnSearchResultsDisplayed;
        _navigator.UserScrolledSomewhere += OnUserScrolledSomewhere;
        _navigator.SearchUiVisibilityChanged += OnGlobalUiVisibilityChanged;
        _navigator.HelpRequested += () => HelpRequested?.Invoke();
        _navigator.CopyVerseText += () => CopyTextRequested?.Invoke(_navigator.CurrentVerse.Text);
        _navigator.CopyVerseName += () => CopyTextRequested?.Invoke(_navigator.CurrentVerse.ToString());
        _navigator.CopyBothTitleAndText += () => CopyTextRequested?.Invoke(
            $"{_navigator.CurrentVerse}{Environment.NewLine}{_navigator.CurrentVerse.Text}");
        _navigator.ChangeBackgroundPlease += OnChangeBackgroundPlease;
        _navigator.InterfaceChange += ToggleInterfaceLayout;

        _linguist.SearchUiVisibilityChanged += OnSearchUiVisibilityChanged;
        _linguist.PressEnterVisibilityChanged += OnPressEnterVisibilityChanged;
        _linguist.AdminSession += HandleAdminSessionRequested;
        _linguist.QuitRequested += () => ExitRequested?.Invoke();

        RefreshProfileBrushes();
        UpdateSearchHintsAndPromptVisibility();
        UpdateSearchVisualState();
        SetBackgroundImage();
    }

    public TerminalViewModel CreateTerminalViewModel()
    {
        var terminal = new TerminalViewModel(
            _profileManager,
            _adminSecurityService,
            _instantSearchEnabled,
            _scrollWheelNavigationEnabled,
            adminPrivilegeCheck: () => _adminSecurityService.IsAdminVerifiedForCurrentUser,
            currentVerseReferenceProvider: () => _navigator.VerseEncodedNumber(),
            verseReferenceFormatter: FormatBibleReference,
            aliasReferenceLookup: alias => _aliasCatalogue.TryResolve(alias, out int reference) ? reference : null,
            aliasForVerseLookup: reference => _aliasCatalogue.FindAlias(reference),
            aliasAssignmentHandler: AssignAlias,
            aliasRemovalHandler: RemoveAlias,
            scrollSpeed: _scrollSpeed,
            keyboardCommandService: _keyboardCommandService,
            automaticVerseFittingEnabled: _automaticVerseFittingEnabled,
            clickConfigurationManager: _clickConfigurationManager);
        terminal.InstantSearchChanged += SetInstantSearchEnabled;
        terminal.ScrollWheelNavigationChanged += SetScrollWheelNavigationEnabled;
        terminal.ScrollSpeedChanged += SetScrollSpeed;
        terminal.AutomaticVerseFittingChanged += SetAutomaticVerseFittingEnabled;
        return terminal;
    }

    /// <summary>Runs the active profile's action for a left/right click on a built-in surface.</summary>
    public bool HandleControlClick(UserInterface control, ClickMouseButton button)
    {
        if (!_clickConfigurationManager.TryGetBinding(control, button, out ClickBinding binding))
            return false;

        switch (binding.Action)
        {
            case ClickActionKind.CloseApplication:
                ExitRequested?.Invoke();
                break;
            case ClickActionKind.ToggleGlobalUi:
                _navigator.ToggleGlobalUi();
                break;
            case ClickActionKind.ToggleHints:
                ToggleNavigationHints();
                break;
            case ClickActionKind.HideControl:
                HideClickControl(control);
                break;
            case ClickActionKind.SwitchTranslation:
                _navigator.SwitchTranslation();
                _verseAliasNeedsRefresh = true;
                InterfaceUpdate();
                QueueNavigationSettingsSave();
                break;
            case ClickActionKind.IncreaseFontSize:
                ChangeClickFontSize(control, binding.Amount ?? 2, increase: true);
                break;
            case ClickActionKind.DecreaseFontSize:
                ChangeClickFontSize(control, binding.Amount ?? 2, increase: false);
                break;
            case ClickActionKind.OpenTerminal:
                // Match the keyboard OpenTerminal action: click bindings must
                // never bypass the account's persisted administrator grant.
                if (_adminSecurityService.IsAdminVerifiedForCurrentUser)
                    AdminTerminalOpenRequested?.Invoke();
                else
                    Debug.WriteLine("Click action 'open-terminal' was blocked: administrator verification is required.");
                break;
            case ClickActionKind.NextProfile:
                SelectNextProfile();
                break;
            case ClickActionKind.SwitchProfile:
                SelectProfileFromClick(binding.ProfileName ?? string.Empty);
                break;
            default:
                return false;
        }

        return true;
    }

    private void HideClickControl(UserInterface control)
    {
        Config config = _profileManager.CurrentProfile.GetControlConfig(control);
        if (!config.IsVisible)
            return;

        config.IsVisible = false;
        NotifyControlVisibilityChanged(control);
        ProfileChanged?.Invoke();
        SaveProfiles();
    }

    private void ChangeClickFontSize(UserInterface control, double amount, bool increase)
    {
        if (!double.IsFinite(amount) || amount <= 0)
            return;

        double delta = increase ? amount : -amount;
        if (control == UserInterface.VerseBox)
        {
            ResizeVerseTextBy(delta);
            return;
        }

        Config config = _profileManager.CurrentProfile.GetControlConfig(control);
        double next = Math.Clamp(config.FontSize + delta, 6, 240);
        if (Math.Abs(next - config.FontSize) < 0.001)
            return;

        config.FontSize = next;
        ProfileChanged?.Invoke();
        SaveProfiles();
    }

    private void NotifyControlVisibilityChanged(UserInterface control)
    {
        switch (control)
        {
            case UserInterface.TitleBox: OnPropertyChanged(nameof(TitleBoxIsVisible)); break;
            case UserInterface.TranslationBox: OnPropertyChanged(nameof(TranslationBoxIsVisible)); break;
            case UserInterface.VerseBox: OnPropertyChanged(nameof(VerseBoxIsVisible)); break;
            case UserInterface.AliasBox: OnPropertyChanged(nameof(AliasBoxIsVisible)); break;
            case UserInterface.FrequencyBox: OnPropertyChanged(nameof(FrequencyBoxIsVisible)); break;
            case UserInterface.HintBox: OnPropertyChanged(nameof(HintBoxIsVisible)); break;
        }
    }

    private void SelectNextProfile()
    {
        Profile[] profiles = _profileManager.Librarian.Children.OfType<Profile>()
            .OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (profiles.Length < 2)
            return;

        int currentIndex = Array.FindIndex(profiles, profile =>
            ReferenceEquals(profile, _profileManager.CurrentProfile));
        int nextIndex = (currentIndex + 1 + profiles.Length) % profiles.Length;
        _profileManager.Librarian.SelectProfile(profiles[nextIndex].Name);
    }

    private void SelectProfileFromClick(string profileName)
    {
        if (string.IsNullOrWhiteSpace(profileName))
            return;
        string result = _profileManager.Librarian.SelectProfile(profileName);
        if (!string.IsNullOrEmpty(result))
            Debug.WriteLine($"Click action could not switch profile: {result}");
    }

    public bool InstantSearchEnabled => _instantSearchEnabled;
    public bool ScrollWheelNavigationEnabled => _scrollWheelNavigationEnabled;
    public int ScrollSpeed => _scrollSpeed;
    public bool AutomaticVerseFittingEnabled => _automaticVerseFittingEnabled;
    public MapService KeyboardMapService => _keyboardMapService;

    /// <summary>
    /// Applies one mouse-wheel gesture to the currently selected Bible
    /// navigation mode. The view filters scrollable controls before calling.
    /// </summary>
    public bool HandleScrollWheel(double verticalDelta)
    {
        if (!_scrollWheelNavigationEnabled || verticalDelta == 0)
            return false;

        State state = _linguist.getState();
        if (state is not (State.B or State.C or State.V))
            return false;

        _manager.BeginUpdateBatch();
        try
        {
            int steps = Math.Max(1, (int)Math.Round(Math.Abs(verticalDelta))) * _scrollSpeed;
            _navigator.ProcessCommand(new Command
            {
                Mode = state,
                Direction = verticalDelta > 0 ? Direct.Up : Direct.Down,
                Quantity = steps
            });
            NavigationAnimationRequested?.Invoke(state);

            InterfaceUpdate(commandWasProcessedByNavigator: true);
            QueueNavigationSettingsSave();
            return true;
        }
        finally
        {
            _manager.EndUpdateBatch();
        }
    }

    public Config GetLayoutConfig(UserInterface control) =>
        _profileManager.CurrentProfile.GetControlConfig(control);

    public IReadOnlyList<DesignElement> CurrentImageDesigns =>
        _profileManager.CurrentProfile.ImageDesigns;

    public IReadOnlyList<DesignElement> CurrentDesigns =>
        _profileManager.CurrentProfile.Designs;

    public Profile CurrentProfile => _profileManager.CurrentProfile;

    public void SetLayoutEditing(bool editing)
    {
        if (IsLayoutEditing == editing) return;
        IsLayoutEditing = editing;
        OnPropertyChanged(nameof(TitleBoxIsVisible));
        OnPropertyChanged(nameof(TranslationBoxIsVisible));
        OnPropertyChanged(nameof(VerseBoxIsVisible));
        OnPropertyChanged(nameof(ModeBoxIsVisible));
        OnPropertyChanged(nameof(RightListSurfaceIsVisible));
        OnPropertyChanged(nameof(FrequencyBoxIsVisible));
        OnPropertyChanged(nameof(AliasBoxIsVisible));
        OnPropertyChanged(nameof(HintBoxIsVisible));
        OnPropertyChanged(nameof(BottomListSurfaceIsVisible));
        OnPropertyChanged(nameof(GuidedSearchSurfaceIsVisible));
        OnPropertyChanged(nameof(BufferBoxIsVisible));
        OnPropertyChanged(nameof(GuidedHudSurfaceIsVisible));
        // List surfaces are animated by the view rather than bound directly,
        // so force a structural visibility refresh when edit mode changes.
        ListUpdate();
    }

    public void SaveProfiles()
    {
        try { _profileManager.Save(); }
        catch (Exception ex) { Debug.WriteLine($"Terminal profiles could not be saved: {ex}"); }
    }

    private void OnClickConfigurationChanged() => SaveProfiles();

    private void OnTerminalProfileChanged(Profile profile)
    {
        SetBackgroundImage();
        RefreshProfileBrushes();
        UpdateSearchVisualState();
        OnPropertyChanged(nameof(TitleBoxIsVisible));
        OnPropertyChanged(nameof(TranslationBoxIsVisible));
        OnPropertyChanged(nameof(VerseBoxIsVisible));
        OnPropertyChanged(nameof(ModeBoxIsVisible));
        OnPropertyChanged(nameof(RightListSurfaceIsVisible));
        OnPropertyChanged(nameof(FrequencyBoxIsVisible));
        OnPropertyChanged(nameof(AliasBoxIsVisible));
        OnPropertyChanged(nameof(HintBoxIsVisible));
        OnPropertyChanged(nameof(BottomListSurfaceIsVisible));
        OnPropertyChanged(nameof(GuidedSearchSurfaceIsVisible));
        OnPropertyChanged(nameof(BufferBoxIsVisible));
        OnPropertyChanged(nameof(GuidedHudSurfaceIsVisible));
        ProfileChanged?.Invoke();
        SaveProfiles();
        ListUpdate();
    }

    private string FormatBibleReference(int encodedReference)
    {
        int bookId = encodedReference / 1_000_000;
        int chapter = (encodedReference / 1_000) % 1_000;
        int verseNumber = encodedReference % 1_000;
        return $"{Verse.GetBookTitle(bookId, _database.TranslationNumber())} {chapter}:{verseNumber}";
    }

    private void AssignAlias(string alias, int encodedReference)
    {
        AliasOverrides? previousOverrides = _appSettings.AliasOverrides;
        bool aliasPreviouslyExisted = _aliasCatalogue.TryResolve(alias, out int previousAliasReference);
        string? previousTargetAlias = _aliasCatalogue.FindAlias(encodedReference);
        if (!_aliasCatalogue.SetAlias(alias, encodedReference))
            throw new InvalidOperationException("The alias could not be assigned to that verse.");

        try
        {
            PersistAliasCatalogueChange(previousOverrides);
        }
        catch
        {
            _aliasCatalogue.RemoveAlias(alias);
            if (aliasPreviouslyExisted)
                _aliasCatalogue.SetAlias(alias, previousAliasReference);
            if (!string.IsNullOrWhiteSpace(previousTargetAlias) &&
                !string.Equals(previousTargetAlias, alias, StringComparison.OrdinalIgnoreCase))
                _aliasCatalogue.SetAlias(previousTargetAlias, encodedReference);
            _appSettings.AliasOverrides = previousOverrides;
            throw;
        }

        _verseAliasNeedsRefresh = true;
        _navigator.InvalidateAliasSuggestionCache();
        _manager.InvalidateNavigationOptions();
        InterfaceUpdate();
    }

    private void RemoveAlias(string alias)
    {
        AliasOverrides? previousOverrides = _appSettings.AliasOverrides;
        if (!_aliasCatalogue.TryResolve(alias, out int previousReference) || !_aliasCatalogue.RemoveAlias(alias))
            throw new InvalidOperationException("The alias no longer exists.");

        try
        {
            PersistAliasCatalogueChange(previousOverrides);
        }
        catch
        {
            _aliasCatalogue.SetAlias(alias, previousReference);
            _appSettings.AliasOverrides = previousOverrides;
            throw;
        }

        _verseAliasNeedsRefresh = true;
        _navigator.InvalidateAliasSuggestionCache();
        _manager.InvalidateNavigationOptions();
        InterfaceUpdate();
    }

    private void PersistAliasCatalogueChange(AliasOverrides? previousOverrides)
    {
        UpdateSettingsSnapshot();
        _appSettings.AliasOverrides = _aliasCatalogue.ExportOverrides(previousOverrides);
        WriteSettingsSnapshotSynchronously();
    }

    private void RefreshProfileBrushes()
    {
        Profile profile = _profileManager.CurrentProfile;
        Config right = profile.GetControlConfig(UserInterface.RightList);
        Config bottom = profile.GetControlConfig(UserInterface.BottomList);
        Config buffer = profile.GetControlConfig(UserInterface.BufferBox);
        Config hud = profile.GetControlConfig(UserInterface.GuidedHud);
        Config search = profile.GetControlConfig(UserInterface.GuidedSearchBox);

        RightListBackgroundBrush = ParseProfileBrush(right.Background, Brushes.Transparent);
        RightListForegroundBrush = ParseProfileBrush(right.Foreground, Brushes.White);
        RightListAccentBrush = ParseProfileBrush(right.Accent, RightListAccentBrush);
        _rightListDefaultBorderBrush = ParseProfileBrush(right.BorderBrush, NormalRightListBorderBrush);
        RightListBorderBrush = _rightListDefaultBorderBrush;

        BottomListBackgroundBrush = ParseProfileBrush(bottom.Background, Brushes.Transparent);
        BottomListForegroundBrush = ParseProfileBrush(bottom.Foreground, Brushes.White);
        BottomListAccentBrush = ParseProfileBrush(bottom.Accent, BottomListAccentBrush);
        _bottomListDefaultBorderBrush = ParseProfileBrush(bottom.BorderBrush, NormalBottomListBorderBrush);
        BottomListBorderBrush = _bottomListDefaultBorderBrush;

        BufferBoxBackgroundBrush = ParseProfileBrush(buffer.Background, Brushes.Transparent);
        BufferBoxForegroundBrush = ParseProfileBrush(buffer.Foreground, Brushes.Black);
        BufferBoxAccentBrush = ParseProfileBrush(buffer.Accent, BufferBoxAccentBrush);
        _bufferBoxDefaultBorderBrush = ParseProfileBrush(buffer.BorderBrush, NormalBufferBorderBrush);
        BufferBoxBorderBrush = _bufferBoxDefaultBorderBrush;

        GuidedHudBackgroundBrush = ParseProfileBrush(hud.Background, HudBackground);
        GuidedHudBorderBrush = ParseProfileBrush(hud.BorderBrush, HudBorder);
        GuidedHudAccentBrush = ParseProfileBrush(hud.Accent, HudAccent);
        GuidedHudForegroundBrush = ParseProfileBrush(hud.Foreground, HudForeground);
        BookModeBackgroundBrush = GuidedHudBackgroundBrush;
        ChapterModeBackgroundBrush = GuidedHudBackgroundBrush;
        VerseModeBackgroundBrush = GuidedHudBackgroundBrush;
        SemicolonCommandBackgroundBrush = GuidedHudBackgroundBrush;

        GuidedSearchBackgroundBrush = ParseProfileBrush(search.Background, HudSearchBackground);
        GuidedSearchForegroundBrush = ParseProfileBrush(search.Foreground, HudSearchForeground);
        GuidedSearchAccentBrush = ParseProfileBrush(search.Accent, HudSearchAccent);
        _guidedSearchDefaultBorderBrush = ParseProfileBrush(search.BorderBrush, HudSearchBorder);
        GuidedSearchBorderBrush = _guidedSearchDefaultBorderBrush;
    }

    private static IBrush ParseProfileBrush(string value, IBrush fallback)
    {
        try { return Brush.Parse(value); }
        catch { return fallback; }
    }

    public void HandleKeyPress(KeyEventArgs e)
    {
        // Resolve every key in the parser's effective context. MainApplication
        // bindings retain priority, including while Search owns input; only an
        // unbound gesture is converted to ordinary text by InputHandler.
        KeyboardContext context = KeyboardContext.FromTrustedContext(_linguist.GetKeyboardContext());
        ResolutionResult resolution = _keyboardResolver.Resolve(
            e,
            context,
            _keyboardMapService.ActiveMap);

        if (resolution.Kind == ResolutionKind.Consumed)
            return;

        if (resolution.HasAction && resolution.ActionId is ActionId actionId)
        {
            if (actionId.Value == ActionIds.OpenTerminal)
            {
                // The gesture remains reserved even when the current account
                // has not completed admin verification.
                if (_adminSecurityService.IsAdminVerifiedForCurrentUser)
                    AdminTerminalOpenRequested?.Invoke();
                return;
            }

            if (actionId.Value == ActionIds.VerseFontRefit)
            {
                RefitCurrentVerseText();
                return;
            }

            if (actionId.Value == ActionIds.VerseFontIncrease)
            {
                ResizeVerseText(+1);
                return;
            }

            if (actionId.Value == ActionIds.VerseFontDecrease)
            {
                ResizeVerseText(-1);
                return;
            }

            if (actionId.Value == ActionIds.ToggleHints)
            {
                // This action is only bound in the Book, Chapter and Verse
                // navigation contexts. In Search, '?' remains ordinary text.
                ToggleNavigationHints();
                return;
            }

            char actionDisplayToken = _inputHandler.ProcessKey(e);
            bool isKnownDisplayControl = actionDisplayToken is
                InputKeyTokens.CtrlF or InputKeyTokens.CtrlB or InputKeyTokens.CtrlD or
                InputKeyTokens.CtrlU or InputKeyTokens.CtrlQ or InputKeyTokens.CtrlBackspace;
            bool needsGestureFallback = actionDisplayToken == '\0' ||
                (actionDisplayToken >= '\uE000' && actionDisplayToken <= '\uE2FF' &&
                 !isKnownDisplayControl);
            string? actionDisplayFallback = null;
            if (needsGestureFallback && resolution.Gesture is Gesture gesture)
            {
                actionDisplayToken = '\0';
                actionDisplayFallback = $"[{GestureParser.Format(gesture)}]";
            }

            HandleInputAction(actionId, actionDisplayToken, actionDisplayFallback);
            return;
        }

        // Anything that did not resolve to an action remains ordinary text.
        char input = _inputHandler.ProcessKey(e);

        // InputHandler uses NUL for keys that have no command representation.
        // Never feed that sentinel into Query/Choice mode as searchable text.
        if (input == '\0')
            return;

        HandleInputCharacter(input);
    }

    private void HandleAdminSessionRequested()
    {
        bool isAlreadyVerified = _adminSecurityService.IsAdminVerifiedForCurrentUser;
        bool accepted = isAlreadyVerified;

        // First unlock: exact query is enforced by Linguist; this second half
        // must match Exodus 28:17 while English KJV is the active translation.
        if (!accepted && AdminUnlockContextValidator.IsValid(
            _navigator.CurrentVerse,
            _database.TranslationNumber()))
        {
            try
            {
                _adminSecurityService.GrantAdminPrivileges();
                accepted = _adminSecurityService.IsAdminVerifiedForCurrentUser;
            }
            catch (Exception ex)
            {
                // Fail closed: a grant that did not reach durable settings is
                // not accepted. The submitted query is then ordinary search.
                Debug.WriteLine($"Admin verification could not be persisted: {ex}");
            }
        }

        _adminUnlockAcceptedForCurrentCommand = accepted;
        if (accepted)
        {
            // The special query is not a normal search. Restore the navigation
            // mode that preceded Search Mode before transferring focus to the
            // terminal, so closing it never leaves the main app in Filter mode.
            _linguist.ExitSearchMode();
            AdminTerminalOpenRequested?.Invoke();
        }
    }

    public void ToggleNavigationHints()
    {
        _optionsVisible = !_optionsVisible;
        if (!_optionsVisible)
        {
            _shortcutLabelCache.Clear();
            _lastKeyboardInstructionKey = null;
        }
        _manager.SetOptionsVisible(_optionsVisible);
        UpdateSearchHintsAndPromptVisibility();
        SaveSettings();
    }

    private void HandleInputCharacter(char input)
    {
        _manager.BeginUpdateBatch();
        try
        {
            // Linguist raises AdminSession synchronously while submitting the exact
            // `sudo -i` query. A successful grant consumes that special command;
            // an unsuccessful first attempt continues through normal Bible search.
            _adminUnlockAcceptedForCurrentCommand = false;
            EntireCommandStatus status = _linguist.Feed(input);
            CompleteLinguistInput(status);
        }
        finally
        {
            _manager.EndUpdateBatch();
        }
    }

    private void HandleInputAction(
        ActionId actionId,
        char displayToken = '\0',
        string? displayFallback = null)
    {
        _manager.BeginUpdateBatch();
        try
        {
            _adminUnlockAcceptedForCurrentCommand = false;
            EntireCommandStatus status = _linguist.FeedAction(actionId, displayToken, displayFallback);
            CompleteLinguistInput(status);
        }
        finally
        {
            _manager.EndUpdateBatch();
        }
    }

    private void CompleteLinguistInput(EntireCommandStatus status)
    {
        bool adminUnlockAccepted = _adminUnlockAcceptedForCurrentCommand;
        _adminUnlockAcceptedForCurrentCommand = false;

        bool commandWasProcessedByNavigator = false;
        bool explicitSearchWasSubmitted = false;
        if (status == EntireCommandStatus.Valid)
        {
            Command? command = _linguist.TakeCommand();
            if (command != null && !adminUnlockAccepted)
            {
                _navigator.ProcessCommand(command);
                NavigationAnimationRequested?.Invoke(command.Mode);
                commandWasProcessedByNavigator = true;

                explicitSearchWasSubmitted =
                    command.Mode == State.Query &&
                    command.Direction == Direct.Absolute &&
                    command.Quantity == 0;

                if (explicitSearchWasSubmitted)
                {
                    // The navigator has already executed this exact draft.
                    // Cancel a pending live-search tick instead of running it twice.
                    _lastInstantSearchDraft = _linguist.CurrentSearchDraft;
                    CancelPendingInstantSearch();
                }
            }
        }

        if (!explicitSearchWasSubmitted)
            RunInstantSearchIfNeeded();
        // Navigation and parser state are already fully processed in order.
        // Defer only presentation work below Input priority. Navigation and
        // parser work is never queued or coalesced; already-pending key events
        // run first, and one latest-state visual refresh follows the burst.
        QueueInterfaceUpdate(commandWasProcessedByNavigator);

        // Only complete commands are written. Partial input and transient
        // search/UI state are deliberately not persisted.
        if (commandWasProcessedByNavigator)
            QueueNavigationSettingsSave();
    }

    private void SetScrollWheelNavigationEnabled(bool enabled)
    {
        _scrollWheelNavigationEnabled = enabled;
        _appSettings.ScrollWheelNavigationEnabled = enabled;
        OnPropertyChanged(nameof(ScrollWheelNavigationEnabled));
        SaveSettings();
    }

    private void SetScrollSpeed(int speed)
    {
        _scrollSpeed = Math.Clamp(speed, 1, 20);
        _appSettings.ScrollSpeed = _scrollSpeed;
        OnPropertyChanged(nameof(ScrollSpeed));
        SaveSettings();
    }

    private void SetAutomaticVerseFittingEnabled(bool enabled)
    {
        if (_automaticVerseFittingEnabled == enabled)
            return;

        _automaticVerseFittingEnabled = enabled;
        if (enabled)
        {
            // Refit the currently displayed verse immediately when returning to
            // auto mode. Reuse an exact cached result when one is available.
            _lastAppliedVerseMeasurementKey = null;
            AdjustVerseFontSize();
        }
        else
        {
            // Manual mode never consults the measurement cache. Drop its entries
            // as well, so the inactive fitting subsystem retains no verse data.
            _verseMeasurementCache.Clear();
            _verseMeasurementLru.Clear();
            _lastAppliedVerseMeasurementKey = null;
        }

        OnPropertyChanged(nameof(AutomaticVerseFittingEnabled));
        QueueNavigationSettingsSave();
    }

    private void SetInstantSearchEnabled(bool enabled)
    {
        if (_instantSearchEnabled == enabled)
        {
            _appSettings.InstantSearchEnabled = enabled;
            return;
        }

        _instantSearchEnabled = enabled;
        _appSettings.InstantSearchEnabled = enabled;
        _lastInstantSearchDraft = null;
        OnPropertyChanged(nameof(InstantSearchEnabled));
        SaveSettings();

        _manager.BeginUpdateBatch();
        try
        {
            if (enabled)
            {
                RunInstantSearchIfNeeded();
                InterfaceUpdate(commandWasProcessedByNavigator: true);
            }
            else
            {
                CancelPendingInstantSearch();
                _linguist.MarkInstantSearchCompleted();
                UpdateSearchHintsAndPromptVisibility();
            }
        }
        finally
        {
            _manager.EndUpdateBatch();
        }
    }

    private void RunInstantSearchIfNeeded()
    {
        if (!_instantSearchEnabled ||
            _linguist.getState() is not (State.Query or State.Filter) ||
            !_linguist.CanRunSearchImmediately)
        {
            CancelPendingInstantSearch();
            return;
        }

        string draft = _linguist.CurrentSearchDraft;
        if (string.IsNullOrWhiteSpace(draft) ||
            string.Equals(draft, _lastInstantSearchDraft, StringComparison.Ordinal))
        {
            CancelPendingInstantSearch();
            return;
        }

        // The currently displayed count belongs to the previous draft. Hide
        // it while this draft is pending so the debounce never shows stale
        // result metadata beside newly typed search text.
        SearchSummaryText = string.Empty;
        SearchSummaryIsVisible = false;

        // Restart the one-shot dispatcher timer for every valid draft change.
        // The shared SQLite connection remains UI-thread-owned; no background
        // task can race normal navigation or translation changes.
        _pendingInstantSearchDraft = draft;
        _instantSearchTimer.Stop();
        _instantSearchTimer.Start();
    }

    private void OnInstantSearchTimerTick(object? sender, EventArgs e)
    {
        _instantSearchTimer.Stop();
        string? draft = _pendingInstantSearchDraft;
        _pendingInstantSearchDraft = null;

        // Validate the snapshot again at execution time. A timer that becomes
        // due after the user changes mode, begins a filter token, or edits the
        // draft must never publish results for stale input.
        if (!_instantSearchEnabled ||
            string.IsNullOrWhiteSpace(draft) ||
            _linguist.getState() is not (State.Query or State.Filter) ||
            !_linguist.CanRunSearchImmediately ||
            !string.Equals(draft, _linguist.CurrentSearchDraft, StringComparison.Ordinal) ||
            string.Equals(draft, _lastInstantSearchDraft, StringComparison.Ordinal))
        {
            return;
        }

        _manager.BeginUpdateBatch();
        try
        {
            _navigator.ProcessCommand(new Command
            {
                Mode = State.Query,
                Quantity = 0,
                Direction = Direct.Absolute,
                SearchText = draft
            });
            NavigationAnimationRequested?.Invoke(State.Query);
            _linguist.MarkInstantSearchCompleted();
            _lastInstantSearchDraft = draft;
            InterfaceUpdate(commandWasProcessedByNavigator: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Instant search could not process the current search draft: {ex}");
        }
        finally
        {
            _manager.EndUpdateBatch();
        }
    }

    private void CancelPendingInstantSearch()
    {
        _instantSearchTimer.Stop();
        _pendingInstantSearchDraft = null;
    }

    public void Introduction()
    {
      InterfaceUpdate();
    }

    private void QueueInterfaceUpdate(bool commandWasProcessedByNavigator = false)
    {
        if (_resourcesReleased)
            return;

        _pendingNavigatorCommandProcessed = commandWasProcessedByNavigator;
        if (_interfaceUpdatePending)
            return;

        _interfaceUpdatePending = true;
        Dispatcher.UIThread.Post(FlushPendingInterfaceUpdate, DispatcherPriority.Background);
    }

    private void FlushPendingInterfaceUpdate()
    {
        if (_resourcesReleased || !_interfaceUpdatePending)
            return;

        _interfaceUpdatePending = false;
        bool commandWasProcessedByNavigator = _pendingNavigatorCommandProcessed;
        _pendingNavigatorCommandProcessed = false;
        InterfaceUpdate(commandWasProcessedByNavigator);
    }

    private void InterfaceUpdate(bool commandWasProcessedByNavigator = false)
    {
        // A synchronous non-keyboard refresh supersedes a pending presentation
        // callback. The callback may still execute, but it will see no pending
        // work and will not repeat this complete update.
        _interfaceUpdatePending = false;
        _pendingNavigatorCommandProcessed = false;
        Verse currentVerse = _navigator.CurrentVerse;
        int translationNumber = _database.TranslationNumber();
        bool displayedVerseChanged = !ReferenceEquals(currentVerse, _lastDisplayedVerse) ||
            translationNumber != _lastDisplayedTranslationNumber;

        if (displayedVerseChanged)
        {
            // Verse data is immutable. Incomplete parser input can trigger an
            // InterfaceUpdate without changing the current verse, so do not
            // rebuild the title, text or translation label on those updates.
            TitleText = currentVerse.ToString();
            VerseText = currentVerse.Text;
            TranslationText = _database.TranslationName().ToUpper();
            _lastDisplayedVerse = currentVerse;
            _lastDisplayedTranslationNumber = translationNumber;
            _verseAliasNeedsRefresh = true;
        }

        if (_verseAliasNeedsRefresh)
        {
            AliasText = _navigator.AliasForCurrentVerse();
            _verseAliasNeedsRefresh = false;
        }

        ModeText = _linguist.ModeString();
        BufferText = _linguist.CurrentCommandInfo();

        State currentState = _linguist.getState();
        if (commandWasProcessedByNavigator)
        {
            BufferState = _navigator.GetCommandVisualState();
        }
        else if (IsClassicLayout || currentState is State.B or State.C or State.V or State.S)
        {
            // In Guided mode a bare mode switch uses the WPF translucent
            // ValidSubtle fill. CurrentCommandInfo deliberately runs first so
            // GetCommandVisualState is the single consumer of that parser flag.
            BufferState = _linguist.GetCommandVisualState(IsClassicLayout);
        }
        else
        {
            // Guided Search has its own panel/border highlighting. Do not
            // consume the normal-state-change flag while rendering that panel.
            BufferState = CommandVisualState.Default;
        }

        GuidedCommandBackgroundBrush = GetCommandBackground(BufferState);
        UpdateGuidedInterface(BufferText, currentState);
        UpdateSearchHintsAndPromptVisibility();
        if (_automaticVerseFittingEnabled)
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
        RefreshSemicolonCommandNotification(currentState);
        UpdateGuidedSearchDisplay(BufferText, currentState);
        UpdateSearchVisualState();

        // Choice results are inserted only after the user tabs into that view.
        // Scroll once when the panel first appears (or is made visible again),
        // while individual j/k/G movements are handled by Navigator's event.
        bool choicePanelJustBecameVisible =
            SearchUiRequestedVisible &&
            currentState == State.Choice &&
            _linguist.SearchResultsAvailable &&
            RightListIsVisible &&
            (_lastRenderedListState != State.Choice || !wasRightListVisible);

        _lastRenderedListState = currentState;
        _lastRenderedRightListVisible = RightListIsVisible;

        // List animation is structural, not navigational. Scroll selection,
        // filtering and ordinary parser updates keep the same item type and
        // visibility, so they do not restart an animation.
        bool rightSurfaceVisible = RightListSurfaceIsVisible;
        bool bottomSurfaceVisible = BottomListSurfaceIsVisible;
        string rightItemTypes = GetItemTypeSignature(RightList);
        string bottomItemTypes = GetItemTypeSignature(BottomList);
        bool animateRight = _hasRenderedListSurfaceState &&
            (rightSurfaceVisible != _lastRenderedRightListSurfaceVisible ||
             (rightSurfaceVisible && rightItemTypes != _lastRenderedRightListItemTypes));
        bool animateBottom = _hasRenderedListSurfaceState &&
            (bottomSurfaceVisible != _lastRenderedBottomListSurfaceVisible ||
             (bottomSurfaceVisible && bottomItemTypes != _lastRenderedBottomListItemTypes));

        if (!_hasRenderedListSurfaceState)
        {
            animateRight = rightSurfaceVisible;
            animateBottom = bottomSurfaceVisible;
        }

        ListSurfaceStateChanged?.Invoke("rightlist", rightSurfaceVisible, animateRight, currentState);
        ListSurfaceStateChanged?.Invoke("bottomlist", bottomSurfaceVisible, animateBottom, currentState);

        _lastRenderedRightListSurfaceVisible = rightSurfaceVisible;
        _lastRenderedBottomListSurfaceVisible = bottomSurfaceVisible;
        _lastRenderedRightListItemTypes = rightItemTypes;
        _lastRenderedBottomListItemTypes = bottomItemTypes;
        _hasRenderedListSurfaceState = true;

        if (choicePanelJustBecameVisible)
            OnUserScrolledSomewhere();
    }

    // Manager list modes are homogeneous (Verse, MarkEntry, or one suggestion
    // type), so the first row completely identifies the visual item template.
    // In particular, never scan a 30k-row search list just to detect its type.
    private static string GetItemTypeSignature(IEnumerable<object?> items) =>
        items.FirstOrDefault()?.GetType().FullName ?? string.Empty;

    private void OnGlobalUiVisibilityChanged(bool visible)
    {
        GlobalUiVisible = visible;
        if (!visible)
        {
            _shortcutLabelCache.Clear();
            _lastKeyboardInstructionKey = null;
        }
        UpdateSearchHintsAndPromptVisibility();
        UpdateSearchVisualState();
    }

    private void OnSearchUiVisibilityChanged(bool visible)
    {
        SearchUiRequestedVisible = visible;

        // A new search session must not show the previous session's count.
        if (visible)
            SearchSummaryText = string.Empty;

        UpdateSearchHintsAndPromptVisibility();
        UpdateSearchVisualState();
    }

    private void OnPressEnterVisibilityChanged(bool visible)
    {
        _enterVisible = visible && !_instantSearchEnabled;
        UpdateSearchHintsAndPromptVisibility();
    }

    private void OnChangeBackgroundPlease(Direct direction)
    {
        Profile profile = _profileManager.CurrentProfile;
        var choices = new List<string>(BackgroundAssetNames.Select(name => "builtin:" + name));
        choices.AddRange(profile.ImageDesigns
            .Where(image => image.IncludeInBackgroundCycle && File.Exists(image.ImagePath))
            .Select(image => image.ImagePath));

        if (choices.Count == 0) return;
        string current = profile.BackgroundImagePath;
        int currentIndex = choices.FindIndex(choice =>
            string.Equals(choice, current, StringComparison.OrdinalIgnoreCase));
        if (currentIndex < 0)
            currentIndex = choices.FindIndex(choice => string.Equals(
                choice, "builtin:" + BackgroundAssetNames[_backgroundIndex], StringComparison.OrdinalIgnoreCase));
        if (currentIndex < 0) currentIndex = 0;

        int offset = direction == Direct.Up ? 1 : -1;
        int nextIndex = (currentIndex + offset + choices.Count) % choices.Count;
        ApplyBackgroundChoice(choices[nextIndex], persist: true);
    }

    /// <summary>Loads the background stored on the active profile, falling back to the last built-in choice.</summary>
    private void SetBackgroundImage()
    {
        string choice = _profileManager.CurrentProfile.BackgroundImagePath;
        if (string.IsNullOrWhiteSpace(choice))
            choice = "builtin:" + BackgroundAssetNames[_backgroundIndex];

        try
        {
            ApplyBackgroundChoice(choice, persist: false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Profile background could not be loaded: {ex}");
            ApplyBackgroundChoice("builtin:" + BackgroundAssetNames[_backgroundIndex], persist: false);
        }
    }

    private void ApplyBackgroundChoice(string choice, bool persist)
    {
        Profile profile = _profileManager.CurrentProfile;
        if (choice.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase))
        {
            string assetName = choice["builtin:".Length..];
            int index = FindBackgroundIndex(assetName);
            assetName = BackgroundAssetNames[index];
            string cacheKey = "builtin:" + assetName;
            Bitmap bitmap = GetOrLoadBackgroundBitmap(cacheKey, () =>
            {
                Uri assetUri = new($"avares://navigationshurely/Assets/{assetName}");
                using var stream = AssetLoader.Open(assetUri);
                return new Bitmap(stream);
            });
            ActivateBackground(cacheKey, bitmap);
            _backgroundIndex = index;
            profile.BackgroundImagePath = "builtin:" + assetName;
        }
        else
        {
            string fullPath = Path.GetFullPath(choice);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("The selected profile background no longer exists.", fullPath);
            if (!ImageAssetStore.IsImageFile(fullPath))
                throw new InvalidDataException("The selected profile background is not a supported image file.");

            Bitmap bitmap = GetOrLoadBackgroundBitmap(fullPath, () => new Bitmap(fullPath));
            ActivateBackground(fullPath, bitmap);
            profile.BackgroundImagePath = fullPath;
        }

        if (persist)
            _profileManager.Save();
    }

    private Bitmap GetOrLoadBackgroundBitmap(string key, Func<Bitmap> load)
    {
        if (_backgroundCache.TryGetValue(key, out LinkedListNode<BackgroundCacheEntry>? existing))
        {
            _backgroundCacheLru.Remove(existing);
            _backgroundCacheLru.AddFirst(existing);
            return existing.Value.Bitmap;
        }

        Bitmap bitmap = load();
        long estimatedBytes = Math.Max(
            1L,
            (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4L);
        var entry = new BackgroundCacheEntry(key, bitmap, estimatedBytes);
        LinkedListNode<BackgroundCacheEntry> node = _backgroundCacheLru.AddFirst(entry);
        _backgroundCache.Add(key, node);
        _backgroundCacheBytes += estimatedBytes;
        return bitmap;
    }

    private void ActivateBackground(string key, Bitmap bitmap)
    {
        // Change the bound source before making any old cache entry eligible
        // for eviction. The active bitmap is always pinned, even when it alone
        // exceeds the cache budget.
        BackgroundImage = bitmap;
        _activeBackgroundCacheKey = key;

        if (_backgroundCache.TryGetValue(key, out LinkedListNode<BackgroundCacheEntry>? node))
        {
            _backgroundCacheLru.Remove(node);
            _backgroundCacheLru.AddFirst(node);
        }

        TrimBackgroundBitmapCache();
    }

    private void TrimBackgroundBitmapCache()
    {
        LinkedListNode<BackgroundCacheEntry>? candidate = _backgroundCacheLru.Last;
        while (_backgroundCacheBytes > BackgroundBitmapCacheBudgetBytes && candidate is not null)
        {
            LinkedListNode<BackgroundCacheEntry>? previous = candidate.Previous;
            BackgroundCacheEntry entry = candidate.Value;

            if (!string.Equals(entry.Key, _activeBackgroundCacheKey, StringComparison.Ordinal))
            {
                _backgroundCacheLru.Remove(candidate);
                _backgroundCache.Remove(entry.Key);
                _backgroundCacheBytes -= entry.EstimatedBytes;
                // Background priority lets the binding/render pipeline finish
                // using the previous source before its native bitmap is freed.
                Dispatcher.UIThread.Post(entry.Bitmap.Dispose, DispatcherPriority.Background);
            }

            candidate = previous;
        }
    }

    /// <summary>Called by the terminal's design-image command after it imports or selects a background.</summary>
    public void SelectTerminalBackground(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
            throw new ArgumentException("An image path is required.", nameof(imagePath));
        ApplyBackgroundChoice(Path.GetFullPath(imagePath), persist: true);
    }

    private static int FindBackgroundIndex(string? assetName)
    {
        int index = Array.FindIndex(
            BackgroundAssetNames,
            candidate => string.Equals(candidate, assetName, StringComparison.OrdinalIgnoreCase));

        return index >= 0
            ? index
            : Array.IndexOf(BackgroundAssetNames, "dbw59.jpg");
    }

    private Dictionary<int, VerseReference> RestoreValidBookmarks(
        Dictionary<int, VerseReference>? savedMarks)
    {
        Dictionary<int, VerseReference> restored = new();
        if (savedMarks is null)
            return restored;

        foreach (KeyValuePair<int, VerseReference> pair in savedMarks)
        {
            VerseReference? reference = pair.Value;
            if (pair.Key <= 0 || reference is null ||
                reference.BookId <= 0 || reference.Chapter <= 0 || reference.VerseNumber <= 0)
            {
                continue;
            }

            // A bookmark can outlive an imported/changed translation. Keep only
            // coordinates that exist in the translation being opened, so a
            // stale mark cannot make a later teleport throw an exception.
            if (_database.GetVerse(reference.BookId, reference.Chapter, reference.VerseNumber) is null)
                continue;

            restored[pair.Key] = new VerseReference
            {
                BookId = reference.BookId,
                Chapter = reference.Chapter,
                VerseNumber = reference.VerseNumber
            };
        }

        return restored;
    }

    /// <summary>
    /// Writes the current settings snapshot synchronously for explicit
    /// preference changes and shutdown. Normal navigation uses the debounced
    /// background writer below.
    /// </summary>
    public void SaveSettings()
    {
        _navigationSettingsSaveTimer.Stop();
        UpdateSettingsSnapshot();

        try
        {
            // This synchronous path is reserved for explicit preference changes
            // and shutdown. Normal completed navigation uses the debounced writer
            // below, so disk flushes never sit on the input/UI thread.
            WriteSettingsSnapshotSynchronously();
        }
        catch (Exception ex)
        {
            // A read-only home directory, full disk, or removable filesystem
            // must not take down navigation. Keep the failure diagnosable.
            Debug.WriteLine($"Settings could not be saved: {ex}");
        }
    }


    private void QueueNavigationSettingsSave()
    {
        if (_resourcesReleased)
            return;

        // Keep a single UI timer alive across a rapid navigation burst. The
        // prior implementation cloned settings, allocated a CancellationTokenSource
        // and started a new delayed Task for every verse, even though all but
        // the final location were immediately superseded.
        _navigationSettingsSaveTimer.Stop();
        _navigationSettingsSaveTimer.Start();
    }

    private void OnNavigationSettingsSaveTimerTick(object? sender, EventArgs e)
    {
        _navigationSettingsSaveTimer.Stop();

        // Capture only the latest location after the input stream has paused.
        // No snapshot, dictionary copy or background task is allocated for an
        // intermediate verse that is never persisted.
        if (!UpdateSettingsSnapshot())
            return;

        AppSettings snapshot = CloneSettingsForPersistence(_appSettings);
        var source = new CancellationTokenSource();
        CancellationTokenSource? previous;
        long generation;

        lock (_settingsSaveSync)
        {
            previous = _queuedNavigationSaveCts;
            _queuedNavigationSaveCts = source;
            generation = ++_settingsSaveGeneration;
        }

        CancelSafely(previous);
        _ = PersistNavigationSettingsAsync(snapshot, source, generation);
    }

    private async Task PersistNavigationSettingsAsync(
        AppSettings snapshot,
        CancellationTokenSource source,
        long generation)
    {
        try
        {
            await _settingsWriteGate.WaitAsync(source.Token).ConfigureAwait(false);
            try
            {
                lock (_settingsSaveSync)
                {
                    if (generation != _settingsSaveGeneration ||
                        !ReferenceEquals(_queuedNavigationSaveCts, source))
                    {
                        return;
                    }
                }

                // SettingsGuy retains its atomic temp-file + durable-flush write;
                // only the thread performing that work has changed.
                await Task.Run(() => _settingsGuy.saVe(snapshot)).ConfigureAwait(false);
            }
            finally
            {
                _settingsWriteGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // A newer navigation superseded this snapshot, or shutdown flushed it.
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Queued navigation settings could not be saved: {ex}");
        }
        finally
        {
            lock (_settingsSaveSync)
            {
                if (ReferenceEquals(_queuedNavigationSaveCts, source))
                    _queuedNavigationSaveCts = null;
            }
            source.Dispose();
        }
    }

    private void WriteSettingsSnapshotSynchronously()
    {
        _navigationSettingsSaveTimer.Stop();
        CancellationTokenSource? pending;
        lock (_settingsSaveSync)
        {
            ++_settingsSaveGeneration;
            pending = _queuedNavigationSaveCts;
            _queuedNavigationSaveCts = null;
        }

        CancelSafely(pending);

        _settingsWriteGate.Wait();
        try
        {
            _settingsGuy.saVe(CloneSettingsForPersistence(_appSettings));
        }
        finally
        {
            _settingsWriteGate.Release();
        }
    }

    private static void CancelSafely(CancellationTokenSource? source)
    {
        try { source?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private static AppSettings CloneSettingsForPersistence(AppSettings source)
    {
        // The mutable collections in AppSettings are replaced, never edited in
        // place, by this ViewModel. Sharing these immutable snapshots keeps the
        // per-navigation debounce cheap while scalar values are captured here.
        return new AppSettings
        {
            LastBookNumber = source.LastBookNumber,
            LastChapterNumber = source.LastChapterNumber,
            LastVerseNumber = source.LastVerseNumber,
            LastTranslationNumber = source.LastTranslationNumber,
            LastPreferredLayout = source.LastPreferredLayout,
            LastOptionsHint = source.LastOptionsHint,
            InstantSearchEnabled = source.InstantSearchEnabled,
            ScrollWheelNavigationEnabled = source.ScrollWheelNavigationEnabled,
            ScrollSpeed = source.ScrollSpeed,
            AutomaticVerseFittingEnabled = source.AutomaticVerseFittingEnabled,
            LastManualVerseFontSize = source.LastManualVerseFontSize,
            VerseFontSizeAdjustment = source.VerseFontSizeAdjustment,
            LastBackgroundAssetName = source.LastBackgroundAssetName,
            LastMarks = source.LastMarks,
            AliasOverrides = source.AliasOverrides,
            AdminVerifiedUserIdentity = source.AdminVerifiedUserIdentity,
            AdminRevocationPasswordHash = source.AdminRevocationPasswordHash,
            AdminRevocationPasswordSalt = source.AdminRevocationPasswordSalt
        };
    }

    private bool UpdateSettingsSnapshot()
    {
        Verse currentVerse = _navigator.CurrentVerse;
        int translationNumber = _database.TranslationNumber();
        int preferredLayout = IsClassicLayout ? 1 : 0;
        string backgroundAssetName = BackgroundAssetNames[_backgroundIndex];
        bool bookmarkDataChanged = _lastCapturedBookmarkVersion != _navigator.BookmarkVersion;

        bool changed = bookmarkDataChanged ||
            _appSettings.LastBookNumber != currentVerse.BookId ||
            _appSettings.LastChapterNumber != currentVerse.Chapter ||
            _appSettings.LastVerseNumber != currentVerse.VerseNumber ||
            _appSettings.LastTranslationNumber != translationNumber ||
            _appSettings.LastPreferredLayout != preferredLayout ||
            _appSettings.LastOptionsHint != _optionsVisible ||
            _appSettings.InstantSearchEnabled != _instantSearchEnabled ||
            _appSettings.ScrollWheelNavigationEnabled != _scrollWheelNavigationEnabled ||
            _appSettings.ScrollSpeed != _scrollSpeed ||
            _appSettings.AutomaticVerseFittingEnabled != _automaticVerseFittingEnabled ||
            (!_automaticVerseFittingEnabled && Math.Abs(_appSettings.LastManualVerseFontSize - VerseSize) > 0.001) ||
            Math.Abs(_appSettings.VerseFontSizeAdjustment - VerseFontSizeAdjustment) > 0.001 ||
            !string.Equals(_appSettings.LastBackgroundAssetName, backgroundAssetName, StringComparison.Ordinal);

        _appSettings.LastBookNumber = currentVerse.BookId;
        _appSettings.LastChapterNumber = currentVerse.Chapter;
        _appSettings.LastVerseNumber = currentVerse.VerseNumber;
        _appSettings.LastTranslationNumber = translationNumber;
        _appSettings.LastPreferredLayout = preferredLayout;
        _appSettings.LastOptionsHint = _optionsVisible;
        _appSettings.InstantSearchEnabled = _instantSearchEnabled;
        _appSettings.ScrollWheelNavigationEnabled = _scrollWheelNavigationEnabled;
        _appSettings.ScrollSpeed = _scrollSpeed;
        _appSettings.AutomaticVerseFittingEnabled = _automaticVerseFittingEnabled;
        if (!_automaticVerseFittingEnabled)
            _appSettings.LastManualVerseFontSize = VerseSize;
        _appSettings.VerseFontSizeAdjustment = VerseFontSizeAdjustment;
        _appSettings.LastBackgroundAssetName = backgroundAssetName;

        // Bookmark data is stable across ordinary verse movement. Only rebuild
        // the persisted dictionary when Navigator reports an actual mark edit.
        if (bookmarkDataChanged)
        {
            _appSettings.LastMarks = _navigator.BookMarks()
                .ToDictionary(
                    pair => pair.Key,
                    pair => new VerseReference
                    {
                        BookId = pair.Value.BookId,
                        Chapter = pair.Value.Chapter,
                        VerseNumber = pair.Value.VerseNumber
                    });
            _lastCapturedBookmarkVersion = _navigator.BookmarkVersion;
        }

        return changed;
    }

    // Unlike the ordinary best-effort settings save, security changes must
    // observe persistence failures so AdminSecurityService can roll back.
    private void PersistAdminSecuritySettings()
    {
        UpdateSettingsSnapshot();
        // Security persistence remains synchronous and failure-visible. This
        // also invalidates any older queued navigation snapshot before writing.
        WriteSettingsSnapshotSynchronously();
    }

    public void ReleaseResources()
    {
        _resourcesReleased = true;
        _navigationSettingsSaveTimer.Stop();
        _navigationSettingsSaveTimer.Tick -= OnNavigationSettingsSaveTimerTick;
        CancelPendingInstantSearch();
        _instantSearchTimer.Tick -= OnInstantSearchTimerTick;
        _linguist.AdminSession -= HandleAdminSessionRequested;
        _profileManager.Librarian.ProfileChanged -= OnTerminalProfileChanged;
        _keyboardMapService.ActiveMapChanged -= OnKeyboardMapChanged;
        _keyboardCommandService.Dispose();
        _clickConfigurationManager.ConfigurationChanged -= OnClickConfigurationChanged;
        _clickConfigurationManager.Dispose();
        BackgroundImage = null;
        foreach (BackgroundCacheEntry entry in _backgroundCacheLru)
            entry.Bitmap.Dispose();
        _backgroundCache.Clear();
        _backgroundCacheLru.Clear();
        _backgroundCacheBytes = 0;
        _activeBackgroundCacheKey = null;
    }

    private void UpdateSearchHintsAndPromptVisibility()
    {
        // This mirrors the WPF visibility expression:
        // Global UI && Search UI requested && parser says the draft can submit.
        RefreshSearchBoxIsVisible =
            GlobalUiVisible && SearchUiRequestedVisible && _enterVisible;
        SearchSummaryIsVisible =
            GlobalUiVisible && SearchUiRequestedVisible &&
            !string.IsNullOrWhiteSpace(SearchSummaryText);
        // Navigation instructions follow the navigation-hints setting, while
        // Search keeps its own exit/refresh instructions independently.
        HintsAreVisible = GlobalUiVisible && (SearchUiRequestedVisible || _optionsVisible);

        // This is the common path while the user is navigating with hints
        // disabled. Clear any previous text once, then avoid calling the hint
        // builder on every verse/command update. Search keeps its own path.
        if (!HintsAreVisible)
        {
            if (!string.IsNullOrEmpty(HintTextOne))
                HintTextOne = string.Empty;
            if (!string.IsNullOrEmpty(SearchRefreshPromptText))
                SearchRefreshPromptText = string.Empty;
            _lastKeyboardInstructionKey = null;
            return;
        }

        UpdateKeyboardInstructionText();
    }

    private void OnKeyboardMapChanged(Map _)
    {
        // Manager listens to the same event and rebuilds the suggestion lists.
        // Refresh the separately rendered instruction labels here.
        _shortcutLabelCache.Clear();
        _lastKeyboardInstructionKey = null;
        UpdateKeyboardInstructionText();
    }

    private void UpdateKeyboardInstructionText()
    {
        // Do not resolve contexts, look up configured gestures or format hint
        // strings while the global UI is hidden.
        if (!GlobalUiVisible)
        {
            HintTextOne = string.Empty;
            SearchRefreshPromptText = string.Empty;
            _lastKeyboardInstructionKey = null;
            return;
        }

        State navigationState = _linguist.getState();
        bool showSearchInstructions = SearchUiRequestedVisible;

        // In B/C/V/S, disabling navigation hints bypasses all hint-string
        // generation. Search instructions are intentionally independent.
        if (!showSearchInstructions &&
            !_optionsVisible &&
            navigationState is State.B or State.C or State.V or State.S)
        {
            HintTextOne = string.Empty;
            SearchRefreshPromptText = string.Empty;
            _lastKeyboardInstructionKey = null;
            return;
        }

        Context currentContext = _linguist.GetKeyboardContext();
        KeyboardInstructionKey instructionKey = new(
            currentContext,
            navigationState,
            showSearchInstructions,
            _optionsVisible,
            GlobalUiVisible,
            _keyboardMapService.ActiveMap);

        // The instruction text depends on mode/context and the effective map,
        // not on the verse number or every character typed into a search query.
        if (_lastKeyboardInstructionKey == instructionKey)
            return;

        _lastKeyboardInstructionKey = instructionKey;

        if (showSearchInstructions)
        {
            string exitShortcut = GetShortcutLabel(new ActionId(ActionIds.SearchExit), currentContext);
            HintTextOne = string.IsNullOrWhiteSpace(exitShortcut)
                ? string.Empty
                : $"Press '{exitShortcut}' again to exit Search Mode";
        }
        else
        {
            // Keep the original hint's meaning, but read each shortcut from
            // the contexts in which those semantic actions are actually used.
            Context modeStartContext = navigationState switch
            {
                State.B => Context.MainBookStart,
                State.C => Context.MainChapterStart,
                State.S => Context.MainSemicolonStart,
                _ => Context.MainVerseStart
            };
            string absoluteShortcut = navigationState switch
            {
                State.C => GetShortcutLabel(new ActionId(ActionIds.MoveAbsolute), Context.MainChapterQuantifier),
                State.V => GetShortcutLabel(new ActionId(ActionIds.MoveAbsolute), Context.MainVerseQuantifier),
                _ => string.Empty
            };
            string semicolonShortcut = GetShortcutLabel(new ActionId(ActionIds.ModeSemicolon), modeStartContext);
            string helpShortcut = GetShortcutLabel(new ActionId(ActionIds.HelpOpen), Context.MainSemicolonStart);

            string absoluteHint = string.IsNullOrWhiteSpace(absoluteShortcut)
                ? string.Empty
                : $"[{absoluteShortcut}]";
            string helpHint = string.IsNullOrWhiteSpace(semicolonShortcut) ||
                              string.IsNullOrWhiteSpace(helpShortcut)
                ? string.Empty
                : semicolonShortcut == ";"
                    ? $"{semicolonShortcut}{helpShortcut} for help"
                    : $"{semicolonShortcut} then {helpShortcut} for help";

            HintTextOne = absoluteHint + helpHint;
        }

        if (showSearchInstructions)
        {
            string submitShortcut = GetShortcutLabel(new ActionId(ActionIds.SearchSubmit), currentContext);
            SearchRefreshPromptText = string.IsNullOrWhiteSpace(submitShortcut)
                ? string.Empty
                : $"Press [{submitShortcut}] to refresh search";
        }
        else
        {
            SearchRefreshPromptText = string.Empty;
        }
    }

    private string GetShortcutLabel(ActionId actionId, Context context)
    {
        var key = (actionId, context);
        if (_shortcutLabelCache.TryGetValue(key, out string? cachedLabel))
            return cachedLabel;

        // Map.GetEffectiveGestures already removes duplicates and sorts by the
        // canonical gesture format. Do not repeat that LINQ pipeline here.
        IReadOnlyList<Gesture> gestures = _keyboardMapService.GetEffectiveGestures(actionId, context);
        string label;
        if (gestures.Count == 0)
        {
            label = string.Empty;
        }
        else
        {
            string[] shortcuts = new string[gestures.Count];
            for (int i = 0; i < gestures.Count; i++)
                shortcuts[i] = GestureParser.FormatForDisplay(gestures[i]);
            label = string.Join(" / ", shortcuts);
        }

        _shortcutLabelCache.Add(key, label);
        return label;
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
        SearchSummaryIsVisible = GlobalUiVisible && SearchUiRequestedVisible;

        _manager.UpdateList();
        UpdateGuidedSearchDisplay(BufferText, _linguist.getState());
        UpdateSearchVisualState();
    }

    private void OnUserScrolledSomewhere()
    {
        int selectedIndex = _navigator.SelectedSearchIndex();
        int resultCount = _navigator.LocatedVerses().Count;
        if (selectedIndex >= 0 && selectedIndex < resultCount)
        {
            SearchSelectionChanged?.Invoke(
                selectedIndex,
                _navigator.SearchResultsVersion);
        }
    }

    public long SearchResultsVersion => _navigator.SearchResultsVersion;

    public bool AreSearchResultsCurrentlyDisplayed =>
        SearchUiRequestedVisible &&
        _linguist.SearchResultsAvailable &&
        (IsGuidedLayout || _linguist.getState() == State.Choice);

    private void UpdateSearchVisualState()
    {
        BufferBoxBorderBrush = _bufferBoxDefaultBorderBrush;
        RightListBorderBrush = _rightListDefaultBorderBrush;
        BottomListBorderBrush = _bottomListDefaultBorderBrush;
        GuidedSearchBorderBrush = _guidedSearchDefaultBorderBrush;

        if (!GlobalUiVisible || !SearchUiRequestedVisible)
            return;

        State state = _linguist.getState();
        switch (state)
        {
            case State.Query:
                if (IsClassicLayout)
                {
                    // WPF Classic identifies the command buffer with the
                    // BufferBox accent; Guided identifies its Search panel.
                    BufferBoxBorderBrush = BufferBoxAccentBrush;
                }
                else
                {
                    GuidedSearchBorderBrush = GuidedSearchAccentBrush;
                }
                break;

            case State.Filter:
                if (BottomListIsVisible && BottomList.Count > 0)
                    BottomListBorderBrush = BottomListAccentBrush;
                else if (!IsClassicLayout)
                    GuidedSearchBorderBrush = GuidedSearchAccentBrush;
                break;

            case State.Choice:
                if (_linguist.SearchResultsAvailable &&
                    RightListIsVisible && RightList.Count > 0)
                {
                    RightListBorderBrush = RightListAccentBrush;
                }
                else if (!IsClassicLayout)
                {
                    GuidedSearchBorderBrush = GuidedSearchAccentBrush;
                }
                break;
        }
    }

    private static IBrush GetCommandBackground(CommandVisualState state) => state switch
    {
        CommandVisualState.Incomplete => CommandIncompleteBrush,
        CommandVisualState.Invalid => CommandInvalidBrush,
        CommandVisualState.Valid => CommandValidBrush,
        CommandVisualState.ValidSubtle => CommandValidSubtleBrush,
        _ => CommandDefaultBrush
    };

    private void UpdateGuidedInterface(string commandInfo, State currentState)
    {
        RefreshSemicolonCommandNotification(currentState);
        if (!IsGuidedLayout)
            return;

        UpdateGuidedVersePosition();
        BookModeText = currentState == State.B ? commandInfo : string.Empty;
        ChapterModeText = currentState == State.C ? commandInfo : string.Empty;
        VerseModeText = currentState == State.V ? commandInfo : string.Empty;
        SemicolonCommandText = currentState == State.S ? commandInfo : string.Empty;

        bool inSearch = currentState is State.Query or State.Filter or State.Choice;
        if (inSearch)
        {
            BookModeBackgroundBrush = GuidedHudBackgroundBrush;
            ChapterModeBackgroundBrush = GuidedHudBackgroundBrush;
            VerseModeBackgroundBrush = GuidedHudBackgroundBrush;
            SemicolonCommandBackgroundBrush = GuidedHudBackgroundBrush;
            BookReferenceBorderBrush = HudNormalReferenceBorder;
            ChapterReferenceBorderBrush = HudNormalReferenceBorder;
            VerseReferenceBorderBrush = HudNormalReferenceBorder;
            UpdateGuidedSearchDisplay(commandInfo, currentState);
            return;
        }

        BookModeBackgroundBrush = currentState == State.B ? GuidedCommandBackgroundBrush : GuidedHudBackgroundBrush;
        ChapterModeBackgroundBrush = currentState == State.C ? GuidedCommandBackgroundBrush : GuidedHudBackgroundBrush;
        VerseModeBackgroundBrush = currentState == State.V ? GuidedCommandBackgroundBrush : GuidedHudBackgroundBrush;
        SemicolonCommandBackgroundBrush = currentState == State.S ? GuidedCommandBackgroundBrush : GuidedHudBackgroundBrush;

        BookReferenceBorderBrush = currentState == State.B ? HudAccent : HudNormalReferenceBorder;
        ChapterReferenceBorderBrush = currentState == State.C ? HudAccent : HudNormalReferenceBorder;
        VerseReferenceBorderBrush = currentState == State.V ? HudAccent : HudNormalReferenceBorder;
        GuidedSearchText = string.Empty;
    }

    private void UpdateGuidedSearchDisplay(string commandInfo, State currentState)
    {
        if (currentState is not (State.Query or State.Filter or State.Choice))
            return;

        string display = commandInfo;
        if (string.IsNullOrWhiteSpace(display))
        {
            display = _linguist.SearchResultsAvailable
                ? $"{_linguist.ModeString()}  ·  {RightList.Count:N0} results ready"
                : _linguist.ModeString();
        }

        GuidedSearchText = display;
    }

    private void UpdateGuidedVersePosition()
    {
        if (!IsGuidedLayout)
            return;

        Verse currentVerse = _navigator.CurrentVerse;
        int translationNumber = _database.TranslationNumber();
        var positionKey = new GuidedVersePositionKey(
            currentVerse.BookId,
            currentVerse.Chapter,
            currentVerse.VerseNumber,
            translationNumber);

        if (_lastGuidedVersePosition == positionKey)
            return;

        string[] bookCodes = GetGuidedBookCodes(translationNumber);

        if (currentVerse.BookId <= 0 || currentVerse.BookId > bookCodes.Length)
            return;

        GuidedBookText = bookCodes[currentVerse.BookId - 1];
        GuidedChapterText = currentVerse.Chapter.ToString(CultureInfo.InvariantCulture);
        GuidedVerseText = currentVerse.VerseNumber.ToString(CultureInfo.InvariantCulture);
        _lastGuidedVersePosition = positionKey;
    }

    private void RefreshSemicolonCommandNotification(State currentState)
    {
        // The parser state is not an observable property. Notify only when
        // that state changes; layout/global-visibility dependencies are
        // already raised by their generated property setters.
        if (_lastSemicolonCommandState == currentState)
            return;

        _lastSemicolonCommandState = currentState;
        OnPropertyChanged(nameof(SemicolonCommandIsVisible));
    }

    private readonly Dictionary<int, string[]> _guidedBookCodes = new();

    private string[] GetGuidedBookCodes(int translationNumber)
    {
        if (_guidedBookCodes.TryGetValue(translationNumber, out string[]? cachedCodes))
            return cachedCodes;

        string[] titles = Enumerable.Range(1, 66)
            .Select(id => Verse.GetBookTitle(id, translationNumber))
            .ToArray();

        string[] names = titles
            .Select(title => new string(title.Where(char.IsLetterOrDigit).ToArray()))
            .ToArray();

        // When one full title prefixes another (e.g. AWIT), use initials for
        // the longer title before finding a unique compact code length.
        for (int i = 0; i < names.Length; i++)
        {
            bool startsWithAnotherTitle = false;
            for (int j = 0; j < names.Length; j++)
            {
                if (i != j && names[i].Length > names[j].Length &&
                    names[i].StartsWith(names[j], StringComparison.Ordinal))
                {
                    startsWithAnotherTitle = true;
                    break;
                }
            }

            if (startsWithAnotherTitle)
            {
                names[i] = string.Concat(titles[i]
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(word => word[0]));
            }
        }

        int codeLength = 1;
        for (; codeLength <= 5; codeLength++)
        {
            string[] candidates = names
                .Select(name => name[..Math.Min(codeLength, name.Length)])
                .ToArray();
            if (candidates.Distinct(StringComparer.Ordinal).Count() == 66)
                break;
        }

        if (codeLength > 5)
            throw new InvalidOperationException("Could not uniquely identify every book.");

        string[] result = names
            .Select(name => name[..Math.Min(codeLength, name.Length)])
            .ToArray();
        _guidedBookCodes[translationNumber] = result;
        return result;
    }

    private void ToggleInterfaceLayout()
    {
        IsClassicLayout = !IsClassicLayout;
        _manager.SetGuidedLayout(IsGuidedLayout);
        UpdateSearchHintsAndPromptVisibility();
    }

    public void SelectGuidedMode(string? modeTag)
    {
        State? target = modeTag switch
        {
            "B" => State.B,
            "C" => State.C,
            "V" => State.V,
            "S" => State.S,
            _ => null
        };

        if (target is null)
            return;

        // Re-selecting S must not erase a partially typed semicolon command.
        if (target.Value != State.S || _linguist.getState() != State.S)
        {
            _manager.BeginUpdateBatch();
            try
            {
                _linguist.SelectNavigationMode(target.Value);
                InterfaceUpdate();
            }
            finally
            {
                _manager.EndUpdateBatch();
            }
        }
    }


    public void HandleRightListItemClick(object? item)
    {
        _manager.BeginUpdateBatch();
        try
        {
            HandleRightListItemClickCore(item);
        }
        finally
        {
            _manager.EndUpdateBatch();
        }
    }

    private void HandleRightListItemClickCore(object? item)
    {
        switch (item)
        {
            case Verse clickedVerse:
                _navigator.SetCurrentVerse(clickedVerse);
                NavigationAnimationRequested?.Invoke(State.V);
                InterfaceUpdate();
                QueueNavigationSettingsSave();
                break;

            case BookNameEntry clickedBook:
                _linguist.ClearSuggestionInput();
                _navigator.ProcessCommand(new Command
                {
                    Mode = State.B,
                    Quantity = clickedBook.BookId,
                    Direction = Direct.Absolute
                });
                NavigationAnimationRequested?.Invoke(State.B);
                InterfaceUpdate(commandWasProcessedByNavigator: true);
                QueueNavigationSettingsSave();
                break;

            case QuantifierEntry clickedQuantifier:
                // A list click invokes the same semantic action as its active
                // shortcut, without fabricating a physical key event. Supply
                // the represented quantity as the display token so the
                // parser's normal command-buffer update also runs for clicks.
                HandleInputAction(
                    clickedQuantifier.ActionId,
                    displayFallback: clickedQuantifier.Quantity.ToString(CultureInfo.InvariantCulture));
                break;

            case AliasSuggestion clickedAlias:
                if (_navigator.SetCurrentVerseByAlias(clickedAlias.Alias))
                {
                    NavigationAnimationRequested?.Invoke(State.S);
                    _linguist.ClearSuggestionInput();
                    InterfaceUpdate();
                    QueueNavigationSettingsSave();
                }
                break;

            // Mark entries are displayed here as a reference, as in the WPF list.
            case MarkEntry:
                break;
        }
    }

    public void HandleBottomListItemClick(object? item)
    {
        _manager.BeginUpdateBatch();
        try
        {
            HandleBottomListItemClickCore(item);
        }
        finally
        {
            _manager.EndUpdateBatch();
        }
    }

    private void HandleBottomListItemClickCore(object? item)
    {
        switch (item)
        {
            case MovementEnderEntry movementEnder:
                HandleInputAction(movementEnder.ActionId);
                break;

            case string filterLabel:
                if (_linguist.RemoveSearchFilter(filterLabel))
                {
                    Command? refreshCommand = _linguist.TakeCommand();
                    if (refreshCommand is not null)
                    {
                        _navigator.ProcessCommand(refreshCommand);
                        NavigationAnimationRequested?.Invoke(refreshCommand.Mode);
                    }

                    // Removing a filter can request a refresh even when the
                    // resulting text matches an earlier draft, so invalidate
                    // the de-duplication key before rerunning the live query.
                    _lastInstantSearchDraft = null;
                    RunInstantSearchIfNeeded();
                    InterfaceUpdate();
                }
                break;
        }
    }

    /// <summary>
    /// Fits only the currently displayed verse. In manual mode this is an
    /// explicit, one-off request: subsequent verse changes still skip fitting.
    /// </summary>
    private void RefitCurrentVerseText()
    {
        _lastAppliedVerseMeasurementKey = null;
        AdjustVerseFontSize(
            force: true,
            applyUserAdjustment: _automaticVerseFittingEnabled);

        // Manual mode intentionally does not retain fitting-cache entries, but
        // the newly fitted size becomes the manual size carried to later verses.
        if (!_automaticVerseFittingEnabled)
            QueueNavigationSettingsSave();
    }

    private void ResizeVerseText(int direction)
    {
        if (direction == 0)
            return;

        ResizeVerseTextBy(direction * VerseFontSizeStep);
    }

    private void ResizeVerseTextBy(double delta)
    {
        if (!double.IsFinite(delta) || Math.Abs(delta) < 0.001)
            return;

        // In auto mode, keep the manual adjustment as an offset on future
        // exact-fit results. In manual mode, the selected size simply carries
        // across verses without invoking the measurement pipeline.
        double minimumSize = _automaticVerseFittingEnabled
            ? MinVerseFontSize
            : MinManualVerseFontSize;
        double nextSize = Math.Clamp(
            VerseSize + delta,
            minimumSize,
            MaxManualVerseFontSize);
        if (Math.Abs(nextSize - VerseSize) < 0.001)
            return;

        VerseSize = nextSize;
        if (_automaticVerseFittingEnabled)
        {
            // Store the user's chosen difference from this verse's exact base
            // fit, rather than accumulating a clamped offset. This keeps the
            // adjustment responsive even when a verse is at a size limit.
            VerseFontSizeAdjustment = Math.Clamp(
                nextSize - _lastFittedBaseVerseFontSize,
                MinVerseFontSize - MaxVerseFontSize,
                MaxManualVerseFontSize - MinVerseFontSize);
        }
        QueueNavigationSettingsSave();
    }

    private void AdjustVerseFontSize(bool force = false, bool applyUserAdjustment = true)
    {
        if (string.IsNullOrWhiteSpace(VerseText))
            return;

        if (VerseWidth <= 0 || VerseHeight <= 0)
            return;

        CultureInfo culture = CultureInfo.CurrentCulture;
        var cacheKey = new VerseMeasurementKey(
            VerseText,
            VerseWidth,
            VerseHeight,
            culture.Name);

        bool useMeasurementCache = _automaticVerseFittingEnabled;
        if (useMeasurementCache && !force && _lastAppliedVerseMeasurementKey == cacheKey)
            return;

        double fittedFontSize;
        if (!useMeasurementCache || force || !TryGetCachedVerseFontSize(cacheKey, out fittedFontSize))
        {
            double low = MinVerseFontSize;
            double high = MaxVerseFontSize;

            while (high - low > 1)
            {
                double middle = (low + high) / 2;

                // Keep the original exact fit test; no estimated line counts
                // or approximate width calculations are used.
                var formatted = new FormattedText(
                    VerseText,
                    culture,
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

            fittedFontSize = low;
            if (useMeasurementCache)
                AddCachedVerseFontSize(cacheKey, fittedFontSize);
        }

        _lastFittedBaseVerseFontSize = fittedFontSize;
        double selectedFontSize = applyUserAdjustment
            ? fittedFontSize + VerseFontSizeAdjustment
            : fittedFontSize;
        VerseSize = Math.Clamp(
            selectedFontSize,
            MinVerseFontSize,
            MaxManualVerseFontSize);
        _lastAppliedVerseMeasurementKey = cacheKey;
    }

    private bool TryGetCachedVerseFontSize(VerseMeasurementKey key, out double fontSize)
    {
        if (!_verseMeasurementCache.TryGetValue(key, out LinkedListNode<VerseMeasurementEntry>? node))
        {
            fontSize = 0;
            return false;
        }

        _verseMeasurementLru.Remove(node);
        _verseMeasurementLru.AddFirst(node);
        fontSize = node.Value.FontSize;
        return true;
    }

    private void AddCachedVerseFontSize(VerseMeasurementKey key, double fontSize)
    {
        if (_verseMeasurementCache.TryGetValue(key, out LinkedListNode<VerseMeasurementEntry>? existing))
        {
            existing.Value = new VerseMeasurementEntry(key, fontSize);
            _verseMeasurementLru.Remove(existing);
            _verseMeasurementLru.AddFirst(existing);
            return;
        }

        LinkedListNode<VerseMeasurementEntry> node =
            _verseMeasurementLru.AddFirst(new VerseMeasurementEntry(key, fontSize));
        _verseMeasurementCache.Add(key, node);

        if (_verseMeasurementCache.Count <= VerseMeasurementCacheCapacity)
            return;

        LinkedListNode<VerseMeasurementEntry>? leastRecentlyUsed = _verseMeasurementLru.Last;
        if (leastRecentlyUsed is null)
            return;

        _verseMeasurementLru.RemoveLast();
        _verseMeasurementCache.Remove(leastRecentlyUsed.Value.Key);
    }
}
