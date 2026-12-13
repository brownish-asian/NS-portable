using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Interactivity;
using navigationshurely.ViewModels;

namespace navigationshurely.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
      base.OnKeyDown(e);

      if (DataContext is MainViewModel vm)
      {
        vm.HandleKeyPress(e);
        e.Handled = true;
      }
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
        vm.Introduction();
      }
    }

}
