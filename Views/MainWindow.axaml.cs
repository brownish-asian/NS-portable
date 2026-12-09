using Avalonia.Input;
using navigationshurely.ViewModels;
using Avalonia.Controls;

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

}
