using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace navigationshurely.Views;

public partial class HelpWindow : Window
{
    private const double ScrollAmount = 36;
    private bool _waitingForSecondG;
    private ScrollViewer? _helpScrollViewer;

    public HelpWindow()
    {
        InitializeComponent();
        _helpScrollViewer = this.FindControl<ScrollViewer>("HelpScrollViewer");
        AddHandler(KeyDownEvent, HelpWindow_PreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void HelpWindow_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);

        if (control)
        {
            switch (e.Key)
            {
                case Key.U:
                    ScrollHalfPageUp();
                    e.Handled = true;
                    return;
                case Key.D:
                    ScrollHalfPageDown();
                    e.Handled = true;
                    return;
                case Key.F:
                    ScrollFullPageDown();
                    e.Handled = true;
                    return;
                case Key.B:
                    ScrollFullPageUp();
                    e.Handled = true;
                    return;
                case Key.Q:
                    Window? ownerWindow = Owner as Window;
                    Close();
                    ownerWindow?.Close();
                    e.Handled = true;
                    return;
                default:
                    return;
            }
        }

        if (e.Key is Key.LeftShift or Key.RightShift or
            Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt)
        {
            return;
        }

        if (_waitingForSecondG)
        {
            _waitingForSecondG = false;
            if (e.Key == Key.G)
            {
                ScrollToTop();
                e.Handled = true;
                return;
            }
        }

        switch (e.Key)
        {
            case Key.Down:
            case Key.J:
                ScrollDown();
                e.Handled = true;
                break;
            case Key.Up:
            case Key.K:
                ScrollUp();
                e.Handled = true;
                break;
            case Key.PageUp:
                ScrollFullPageUp();
                e.Handled = true;
                break;
            case Key.PageDown:
                ScrollFullPageDown();
                e.Handled = true;
                break;
            case Key.G:
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                    ScrollToBottom();
                else
                    _waitingForSecondG = true;
                e.Handled = true;
                break;
            case Key.F:
            case Key.X:
            case Key.Escape:
            case Key.Q:
                Close();
                e.Handled = true;
                break;
        }
    }

    private void ScrollDown() =>
        ScrollTo(_helpScrollViewer?.Offset.Y + ScrollAmount ?? ScrollAmount);

    private void ScrollUp() =>
        ScrollTo((_helpScrollViewer?.Offset.Y ?? 0) - ScrollAmount);

    private void ScrollHalfPageDown() =>
        ScrollTo((_helpScrollViewer?.Offset.Y ?? 0) + (_helpScrollViewer?.Viewport.Height ?? 0) / 2);

    private void ScrollHalfPageUp() =>
        ScrollTo((_helpScrollViewer?.Offset.Y ?? 0) - (_helpScrollViewer?.Viewport.Height ?? 0) / 2);

    private void ScrollFullPageDown() =>
        ScrollTo((_helpScrollViewer?.Offset.Y ?? 0) + (_helpScrollViewer?.Viewport.Height ?? 0));

    private void ScrollFullPageUp() =>
        ScrollTo((_helpScrollViewer?.Offset.Y ?? 0) - (_helpScrollViewer?.Viewport.Height ?? 0));

    private void ScrollToTop() => ScrollTo(0);

    private void ScrollToBottom() =>
        ScrollTo(_helpScrollViewer?.Extent.Height ?? 0);

    private void ScrollTo(double verticalOffset)
    {
        if (_helpScrollViewer is null)
            return;

        double maximum = System.Math.Max(
            0,
            _helpScrollViewer.Extent.Height - _helpScrollViewer.Viewport.Height);

        _helpScrollViewer.Offset = new Avalonia.Vector(
            _helpScrollViewer.Offset.X,
            System.Math.Clamp(verticalOffset, 0, maximum));
    }
}
