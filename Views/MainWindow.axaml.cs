using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using navigationshurely.data;
using navigationshurely.ViewModels;
using navigationshurely.layout;
using navigationshurely.profiling;
using navigationshurely.terminal;
using navigationshurely.normalmodels;
using navigationshurely.click;

namespace navigationshurely.Views;

public partial class MainWindow : Window
{
    private HelpWindow? _helpWindow;
    private LayoutManager? _layoutManager;
    private CustomDesignRenderer? _designRenderer;
    private Control[] _allAnimationTargets = Array.Empty<Control>();
    private readonly ControlAnimator _controlAnimator = new();
    private bool _searchScrollCallbackPending;
    private int _pendingSearchScrollIndex = -1;
    private long _pendingSearchScrollResultsVersion;

    public MainWindow()
    {
        InitializeComponent();
        AdminTerminalPanel.CloseAnimationCompleted += OnTerminalPanelCloseAnimationCompleted;
        AdminTerminalPanel.FreeMoveHideCompleted += OnFreeMoveHideCompleted;
        AdminTerminalPanel.BackgroundImageRequested += OnTerminalBackgroundImageRequested;
        Closed += MainWindow_Closed;
        Deactivated += MainWindow_Deactivated;

        // Tunnel keyboard input before ListBox (or another focused child) can
        // consume navigation keys. This mirrors WPF PreviewKeyDown and keeps
        // the search parser in control of Tab, Enter, arrows and Ctrl chords.
        AddHandler(KeyDownEvent, MainWindow_PreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(InputElement.PointerWheelChangedEvent, MainWindow_PointerWheelChanged, RoutingStrategies.Tunnel);
        AddHandler(InputElement.PointerPressedEvent, MainWindow_PointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void MainWindow_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // A layout drag takes precedence over click actions. The terminal and
        // custom designs likewise own their own pointer interactions.
        if (_layoutManager?.IsEnabled == true)
        {
            // The manager also handles the canvas tunnel event (registered with
            // handledEventsToo); consume here so nothing outside MainCanvas acts.
            e.Handled = true;
            return;
        }

        if (DataContext is not MainViewModel vm ||
            AdminTerminalPanel.IsVisible ||
            _designRenderer?.IsWithinCustomDesign(e.Source as Visual) == true)
            return;

        var properties = e.GetCurrentPoint(this).Properties;
        ClickMouseButton button;
        if (properties.IsLeftButtonPressed)
            button = ClickMouseButton.Left;
        else if (properties.IsRightButtonPressed)
            button = ClickMouseButton.Right;
        else
            return;

        UserInterface? control = FindClickSurface(e.Source as Visual);
        if (!control.HasValue || !vm.HandleControlClick(control.Value, button))
            return;

        e.Handled = true;
    }

    private UserInterface? FindClickSurface(Visual? source)
    {
        while (source is not null)
        {
            if (ReferenceEquals(source, TitleBox)) return UserInterface.TitleBox;
            if (ReferenceEquals(source, TranslationBox)) return UserInterface.TranslationBox;
            if (ReferenceEquals(source, VerseBox)) return UserInterface.VerseBox;
            if (ReferenceEquals(source, aliasBox)) return UserInterface.AliasBox;
            if (ReferenceEquals(source, frequencyBox)) return UserInterface.FrequencyBox;
            if (ReferenceEquals(source, HintBoxOne)) return UserInterface.HintBox;
            source = source.GetVisualParent();
        }
        return null;
    }

    private void MainWindow_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        // FreeMove owns wheel input application-wide, including when the
        // pointer is over a nested custom ScrollViewer or ListBox.
        if (_layoutManager?.IsEnabled == true)
        {
            e.Handled = true;
            return;
        }

        if (DataContext is not MainViewModel vm ||
            AdminTerminalPanel.IsVisible ||
            _designRenderer?.IsWithinCustomDesign(e.Source as Visual) == true ||
            IsWithinListOrScrollViewer(e.Source as Visual))
        {
            return;
        }

        if (vm.HandleScrollWheel(e.Delta.Y))
            e.Handled = true;
    }

    private static bool IsWithinListOrScrollViewer(Visual? element)
    {
        while (element is not null)
        {
            if (element is ListBox or ScrollViewer)
                return true;

            element = element.GetVisualParent();
        }

        return false;
    }

    private void MainWindow_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // The terminal overlay has priority over ordinary application input.
        if (AdminTerminalPanel.IsVisible)
            return;

        // FreeMove must be checked before custom-control focus. A focused
        // TextBox must not be able to swallow Escape or receive editor keystrokes.
        if (_layoutManager?.IsEnabled == true)
        {
            if (e.Key == Key.Q && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                Close();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                _layoutManager.SetEditMode(false);
                AdminTerminalPanel.RestoreAfterFreeMove();
                e.Handled = true;
                return;
            }

            // Freemove owns all application keys until Escape; do not leak them
            // into the Bible parser or allow custom controls to process them.
            e.Handled = true;
            return;
        }

        // Outside FreeMove, interactive custom designs retain normal keyboard
        // input (notably caret editing in their TextBoxes).
        if (_designRenderer?.IsWithinCustomDesign(e.Source as Visual) == true)
            return;

        if (DataContext is MainViewModel vm)
            vm.HandleKeyPress(e);

        // The main window owns keyboard input while the terminal is closed.
        e.Handled = true;
    }

    private void GuidedModeBox_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (DataContext is MainViewModel vm &&
            vm.IsGuidedLayout &&
            sender is Control control)
        {
            vm.SelectGuidedMode(control.Tag?.ToString());
            e.Handled = true;
        }
    }

    private void OnSearchSelectionChanged(int selectedIndex, long resultsVersion)
    {
        // Keep only the newest selection while a dispatcher callback is
        // pending. Repeated j/k/G movements therefore schedule one scroll,
        // not a queue of obsolete scroll operations.
        _pendingSearchScrollIndex = selectedIndex;
        _pendingSearchScrollResultsVersion = resultsVersion;
        if (_searchScrollCallbackPending)
            return;

        _searchScrollCallbackPending = true;
        Dispatcher.UIThread.Post(
            FlushPendingSearchScroll,
            DispatcherPriority.Background);
    }

    private void FlushPendingSearchScroll()
    {
        _searchScrollCallbackPending = false;

        if (DataContext is not MainViewModel vm ||
            !rightList.IsVisible ||
            !vm.AreSearchResultsCurrentlyDisplayed ||
            _pendingSearchScrollResultsVersion != vm.SearchResultsVersion ||
            _pendingSearchScrollIndex < 0 ||
            _pendingSearchScrollIndex >= rightList.ItemCount)
        {
            return;
        }

        // Avalonia provides index-based scrolling; no Items.Contains linear
        // membership scan is needed for each selection movement.
        rightList.ScrollIntoView(_pendingSearchScrollIndex);
    }

    private void rightList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
      // Clear the visual selection immediately so the same row can be clicked again.
      object? selectedItem = rightList.SelectedItem;
      if (selectedItem is null)
        return;

      rightList.SelectedItem = null;

      if (DataContext is MainViewModel vm)
      {
        vm.HandleRightListItemClick(selectedItem);
      }
    }

    private void bottomList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
      object? selectedItem = bottomList.SelectedItem;
      if (selectedItem is null)
        return;

      // Clear selection immediately so the same chip can be clicked again.
      bottomList.SelectedItem = null;

      if (DataContext is MainViewModel vm)
        vm.HandleBottomListItemClick(selectedItem);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
      base.OnLoaded(e);

      if (DataContext is MainViewModel vm)
      {
        vm.SearchSelectionChanged += OnSearchSelectionChanged;
        vm.HelpRequested += OnHelpRequested;
        vm.CopyTextRequested += OnCopyTextRequested;
        vm.ExitRequested += OnExitRequested;
        vm.AdminTerminalOpenRequested += OnAdminTerminalOpenRequested;
        vm.ProfileChanged += OnProfileChanged;
        vm.NavigationAnimationRequested += OnNavigationAnimationRequested;
        vm.ListSurfaceStateChanged += OnListSurfaceStateChanged;
        _layoutManager = new LayoutManager(
            MainCanvas,
            new Dictionary<UserInterface, Control>
            {
                [UserInterface.TitleBox] = TitleBox,
                [UserInterface.TranslationBox] = TranslationBox,
                [UserInterface.VerseBox] = VerseBox,
                [UserInterface.ModeBox] = ModeBox,
                [UserInterface.RightList] = rightListBorder,
                [UserInterface.FrequencyBox] = frequencyBox,
                [UserInterface.AliasBox] = aliasBox,
                [UserInterface.HintBox] = HintBoxOne,
                [UserInterface.BottomList] = bottomListBorder,
                [UserInterface.GuidedSearchBox] = searchBorder,
                [UserInterface.BufferBox] = BufferBoxBorder,
                [UserInterface.GuidedHud] = guidedHudRegion
            },
            new Dictionary<ResizeHandle, Border>
            {
                [ResizeHandle.NorthWest] = gripNorthWest,
                [ResizeHandle.North] = gripNorth,
                [ResizeHandle.NorthEast] = gripNorthEast,
                [ResizeHandle.East] = gripEast,
                [ResizeHandle.SouthEast] = gripSouthEast,
                [ResizeHandle.South] = gripSouth,
                [ResizeHandle.SouthWest] = gripSouthWest,
                [ResizeHandle.West] = gripWest
            },
            vm.GetLayoutConfig,
            layoutSelectionOutline,
            layoutEditorStatus,
            vm.SaveProfiles,
            vm.SetLayoutEditing,
            (width, height) => { vm.VerseWidth = width; vm.VerseHeight = height; },
            guidedHudEditSurface);
        _layoutManager.ApplyProfile();
        _designRenderer ??= new CustomDesignRenderer(MainCanvas);
        RefreshProfileDesigns(vm);
        vm.Introduction();
      }
    }

    private void OnNavigationAnimationRequested(State mode)
    {
        if (DataContext is not MainViewModel viewModel)
            return;

        string trigger = mode.ToString();
        foreach (AnimationRule rule in viewModel.CurrentProfile.AnimationRules)
        {
            if (!rule.Trigger.Equals("all", StringComparison.OrdinalIgnoreCase) &&
                !rule.Trigger.Equals(trigger, StringComparison.OrdinalIgnoreCase))
                continue;

            // Lists have their own structural animation path. Excluding them
            // here prevents ordinary j/k, filtering and parser input from
            // repeatedly restarting their default fades.
            bool isListRule = rule.Target.Equals("rightlist", StringComparison.OrdinalIgnoreCase) ||
                rule.Target.Equals("bottomlist", StringComparison.OrdinalIgnoreCase);
            if (isListRule)
                continue;

            if (rule.Target.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                foreach (Control target in _allAnimationTargets)
                    _controlAnimator.Animate(target, rule.Effect, rule.DurationMs);
            }
            else if (FindAnimationTarget(rule.Target) is Control target)
            {
                _controlAnimator.Animate(target, rule.Effect, rule.DurationMs);
            }
        }
    }

    private void OnListSurfaceStateChanged(string target, bool isVisible, bool animate, State mode)
    {
        if (DataContext is not MainViewModel viewModel)
            return;

        Control surface = target.Equals("rightlist", StringComparison.OrdinalIgnoreCase)
            ? rightListBorder
            : bottomListBorder;

        if (!animate)
        {
            // A stable list state must not cancel an animation already in
            // progress. This keeps ordinary typing/scrolling from cutting a
            // fade-in or fade-out short while the list itself is unchanged.
            if (_controlAnimator.IsAnimating(surface) &&
                _controlAnimator.IsAnimatingOut(surface) == !isVisible)
                return;

            _controlAnimator.Cancel(surface);
            surface.IsVisible = isVisible;
            return;
        }

        string trigger = mode.ToString();
        AnimationRule? rule = viewModel.CurrentProfile.AnimationRules.LastOrDefault(candidate =>
            (candidate.Target.Equals(target, StringComparison.OrdinalIgnoreCase) ||
             candidate.Target.Equals("all", StringComparison.OrdinalIgnoreCase)) &&
            (candidate.Trigger.Equals("all", StringComparison.OrdinalIgnoreCase) ||
             candidate.Trigger.Equals(trigger, StringComparison.OrdinalIgnoreCase)));

        if (rule is null)
        {
            _controlAnimator.Cancel(surface);
            surface.IsVisible = isVisible;
            return;
        }

        if (isVisible)
        {
            surface.IsVisible = true;
            _controlAnimator.Animate(surface, rule.Effect, rule.DurationMs);
        }
        else if (surface.IsVisible)
        {
            _controlAnimator.AnimateOut(surface, rule.Effect, rule.DurationMs,
                () => surface.IsVisible = false);
        }
    }

    private void RefreshAllAnimationTargets()
    {
        var targets = new List<Control>(10 + (_designRenderer?.RenderedElements.Count ?? 0))
        {
            TitleBox,
            TranslationBox,
            VerseBox,
            frequencyBox,
            aliasBox,
            HintBoxOne,
            ModeBox,
            guidedHudRegion,
            searchBorder,
            BufferBoxBorder
        };

        if (_designRenderer is not null)
        {
            foreach (Control control in _designRenderer.RenderedElements)
            {
                if (!targets.Contains(control))
                    targets.Add(control);
            }
        }

        _allAnimationTargets = targets.ToArray();
    }

    private Control? FindAnimationTarget(string target)
    {
        string key = target.Replace("_", string.Empty).Replace("-", string.Empty);
        Control? builtIn = key.ToLowerInvariant() switch
        {
            "titlebox" => TitleBox,
            "translationbox" => TranslationBox,
            "versebox" => VerseBox,
            "frequencybox" => frequencyBox,
            "aliasbox" => aliasBox,
            "hintbox" => HintBoxOne,
            "modebox" => ModeBox,
            "rightlist" => rightListBorder,
            "bottomlist" => bottomListBorder,
            "guidedhud" => guidedHudRegion,
            "guidedsearchbox" => searchBorder,
            "bufferbox" => BufferBoxBorder,
            _ => null
        };
        return builtIn ?? _designRenderer?.Find(target);
    }

    private void OnHelpRequested()
    {
        if (_helpWindow is not null)
        {
            _helpWindow.Activate();
            return;
        }

        _helpWindow = new HelpWindow();
        _helpWindow.Closed += (_, _) => _helpWindow = null;
        _helpWindow.Show(this);
    }

    private async void OnCopyTextRequested(string text)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(text);
        }
        catch (Exception)
        {
            // Clipboard access can be unavailable on some desktop sessions.
            // Keep a platform clipboard failure from interrupting navigation.
        }
    }

    private void OnExitRequested() => Close();

    private void OnAdminTerminalOpenRequested()
    {
        if (DataContext is MainViewModel vm)
            AdminTerminalPanel.OpenPanel(vm.CreateTerminalViewModel());
    }

    private void OnTerminalBackgroundImageRequested(string imagePath)
    {
        if (DataContext is MainViewModel vm)
            vm.SelectTerminalBackground(imagePath);
    }

    private void OnFreeMoveHideCompleted()
    {
        _layoutManager?.SetEditMode(true);
        Focus();
    }

    private void OnProfileChanged()
    {
        // Dispose references to the previous profile's controls before the
        // renderer detaches and replaces them.
        _layoutManager?.InvalidateForProfileChange();
        _layoutManager?.RefreshProfile();
        if (DataContext is MainViewModel vm)
            RefreshProfileDesigns(vm);
    }

    private void RefreshProfileDesigns(MainViewModel viewModel)
    {
        _designRenderer ??= new CustomDesignRenderer(MainCanvas);
        _layoutManager?.SetCustomDesignTargets(Array.Empty<(DesignElement Design, Control Control)>(),
            _designRenderer.IsCurrent, _designRenderer.ApplyGeometry);
        _designRenderer.Refresh(viewModel.CurrentDesigns, viewModel.GetLayoutConfig(UserInterface.GuidedHud));
        _layoutManager?.SetCustomDesignTargets(_designRenderer.LayoutTargets,
            _designRenderer.IsCurrent, _designRenderer.ApplyGeometry);
        RefreshAllAnimationTargets();
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        _layoutManager?.HandleWindowDeactivated();
    }

    private void OnTerminalPanelCloseAnimationCompleted()
    {
        if (IsVisible)
        {
            Activate();
            Focus();
        }
    }

    private void MainWindow_Closed(object? sender, System.EventArgs e)
    {
        AdminTerminalPanel.BackgroundImageRequested -= OnTerminalBackgroundImageRequested;
        Deactivated -= MainWindow_Deactivated;
        _layoutManager?.Dispose();
        _layoutManager = null;
        _controlAnimator.Dispose();
        _designRenderer?.Dispose();
        _designRenderer = null;
        _allAnimationTargets = Array.Empty<Control>();
        if (DataContext is MainViewModel vm)
        {
            vm.SearchSelectionChanged -= OnSearchSelectionChanged;
            vm.HelpRequested -= OnHelpRequested;
            vm.CopyTextRequested -= OnCopyTextRequested;
            vm.ExitRequested -= OnExitRequested;
            vm.AdminTerminalOpenRequested -= OnAdminTerminalOpenRequested;
            vm.ProfileChanged -= OnProfileChanged;
            vm.NavigationAnimationRequested -= OnNavigationAnimationRequested;
            vm.ListSurfaceStateChanged -= OnListSurfaceStateChanged;
            // Keep the profile filesystem's final durable snapshot separate
            // from ordinary settings and Bible navigation persistence.
            vm.SaveProfiles();
            vm.SaveSettings();
            vm.ReleaseResources();
        }

        _helpWindow?.Close();
        _helpWindow = null;

        AdminTerminalPanel.CloseAnimationCompleted -= OnTerminalPanelCloseAnimationCompleted;
        AdminTerminalPanel.FreeMoveHideCompleted -= OnFreeMoveHideCompleted;
        AdminTerminalPanel.ReleaseResources();
    }
}
