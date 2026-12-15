using System;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using navigationshurely.data;
using navigationshurely.ViewModels;

namespace navigationshurely.Views;

public partial class MainWindow : Window
{
    private HelpWindow? _helpWindow;
    private TerminalWindow? _terminalWindow;

    public MainWindow()
    {
        InitializeComponent();
        Closed += MainWindow_Closed;

        // Tunnel keyboard input before ListBox (or another focused child) can
        // consume navigation keys. This mirrors WPF PreviewKeyDown and keeps
        // the search parser in control of Tab, Enter, arrows and Ctrl chords.
        AddHandler(KeyDownEvent, MainWindow_PreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void MainWindow_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.HandleKeyPress(e);

        // The main window owns keyboard input, just like the WPF application.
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
        if (_terminalWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            existing.FocusCommandLine();
            return;
        }

        _terminalWindow = new TerminalWindow();
        _terminalWindow.Closed += (_, _) =>
        {
            _terminalWindow = null;
            if (IsVisible)
            {
                Activate();
                Focus();
            }
        };
        _terminalWindow.Show(this);
    }

    private void MainWindow_Closed(object? sender, System.EventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.SearchSelectionChanged -= OnSearchSelectionChanged;
            vm.HelpRequested -= OnHelpRequested;
            vm.CopyTextRequested -= OnCopyTextRequested;
            vm.ExitRequested -= OnExitRequested;
            vm.AdminTerminalOpenRequested -= OnAdminTerminalOpenRequested;
            vm.SaveSettings();
            vm.ReleaseResources();
        }

        _helpWindow?.Close();
        _helpWindow = null;

        _terminalWindow?.Close();
        _terminalWindow = null;
    }
}
