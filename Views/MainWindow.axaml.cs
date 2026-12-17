using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using navigationshurely.data;
using navigationshurely.ViewModels;
using navigationshurely.layout;
using navigationshurely.profiling;
using navigationshurely.terminal;

namespace navigationshurely.Views;

public partial class MainWindow : Window
{
    private HelpWindow? _helpWindow;
    private LayoutManager? _layoutManager;
    private readonly List<Image> _renderedProfileImages = new();
    private readonly Dictionary<string, Bitmap> _profileImageCache = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow()
    {
        InitializeComponent();
        AdminTerminalPanel.CloseAnimationCompleted += OnTerminalPanelCloseAnimationCompleted;
        AdminTerminalPanel.FreeMoveHideCompleted += OnFreeMoveHideCompleted;
        AdminTerminalPanel.BackgroundImageRequested += OnTerminalBackgroundImageRequested;
        Closed += MainWindow_Closed;

        // Tunnel keyboard input before ListBox (or another focused child) can
        // consume navigation keys. This mirrors WPF PreviewKeyDown and keeps
        // the search parser in control of Tab, Enter, arrows and Ctrl chords.
        AddHandler(KeyDownEvent, MainWindow_PreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void MainWindow_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // The terminal panel owns ordinary typing and edit keys. While the
        // overlay is visible, its own tunnel handler owns
        // terminal shortcuts and the main Bible command parser stays inactive.
        if (AdminTerminalPanel.IsVisible)
            return;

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
            // into the Bible's navigation parser.
            e.Handled = true;
            return;
        }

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

    private void OnSearchSelectionChanged(Verse? verse)
    {
        if (verse is null)
            return;

        // The first search submission happens in Filter mode, before the
        // results ListBox is populated. Ignore that notification; ListUpdate
        // will announce the selected verse again when Choice mode is shown.
        Dispatcher.UIThread.Post(() =>
        {
            if (rightList.IsVisible && rightList.Items.Contains(verse))
                rightList.ScrollIntoView(verse);
        });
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
        RefreshProfileImageOverlays(vm);
        vm.Introduction();
      }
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
        _layoutManager?.RefreshProfile();
        if (DataContext is MainViewModel vm)
            RefreshProfileImageOverlays(vm);
    }

    private void RefreshProfileImageOverlays(MainViewModel viewModel)
    {
        foreach (Image oldImage in _renderedProfileImages)
            MainCanvas.Children.Remove(oldImage);
        _renderedProfileImages.Clear();

        foreach (ImageDesign design in viewModel.CurrentImageDesigns.OrderBy(item => item.ZIndex))
        {
            if (string.IsNullOrWhiteSpace(design.ImagePath) || !File.Exists(design.ImagePath))
                continue;

            try
            {
                string fullPath = Path.GetFullPath(design.ImagePath);
                if (!_profileImageCache.TryGetValue(fullPath, out Bitmap? bitmap))
                {
                    bitmap = new Bitmap(fullPath);
                    _profileImageCache.Add(fullPath, bitmap);
                }

                var image = new Image
                {
                    Source = bitmap,
                    Width = Math.Clamp(design.Width, 1, 20000),
                    Height = Math.Clamp(design.Height, 1, 20000),
                    Opacity = Math.Clamp(design.Opacity, 0, 1),
                    Stretch = Stretch.UniformToFill,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(image, design.Left);
                Canvas.SetTop(image, design.Top);
                image.ZIndex = design.ZIndex;
                MainCanvas.Children.Add(image);
                _renderedProfileImages.Add(image);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Could not render profile image '{design.Name}': {ex}");
            }
        }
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
        if (DataContext is MainViewModel vm)
        {
            vm.SearchSelectionChanged -= OnSearchSelectionChanged;
            vm.HelpRequested -= OnHelpRequested;
            vm.CopyTextRequested -= OnCopyTextRequested;
            vm.ExitRequested -= OnExitRequested;
            vm.AdminTerminalOpenRequested -= OnAdminTerminalOpenRequested;
            vm.ProfileChanged -= OnProfileChanged;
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
