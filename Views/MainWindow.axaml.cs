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

    protected override void OnLoaded(RoutedEventArgs e)
    {
      base.OnLoaded(e);

      if (DataContext is MainViewModel vm)
      {
        vm.Introduction();
      }
    }

}
