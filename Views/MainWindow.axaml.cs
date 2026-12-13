using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using navigationshurely.data;
using navigationshurely.ViewModels;

namespace navigationshurely.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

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
        vm.Introduction();
      }
    }

}
