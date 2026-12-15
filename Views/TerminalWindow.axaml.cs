using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using navigationshurely.admininput;
using navigationshurely.layout;
using navigationshurely.terminal;

namespace navigationshurely.Views;

public partial class TerminalWindow : Window
{
    private static readonly TimeSpan AnimationDuration = TimeSpan.FromMilliseconds(500);
    private const double OpenStartOffset = 400;
    private const double CloseEndOffset = 900;
    private readonly TranslateTransform _slideTransform = new();
    private readonly AdminInputHandler _inputHandler = new();
    private readonly TerminalLayoutManager _layoutManager = new();
    private bool _isClosing;

    public TerminalWindow()
    {
        InitializeComponent();

        DataContext = new TerminalViewModel();
        TerminalBorder.RenderTransform = _slideTransform;

        if (DataContext is TerminalViewModel viewModel)
        {
            viewModel.ExitRequested += BeginAnimatedClose;
            viewModel.Transcript.CollectionChanged += Transcript_CollectionChanged;
        }

        AddHandler(KeyDownEvent, TerminalWindow_KeyDown, RoutingStrategies.Tunnel);
        Opened += TerminalWindow_Opened;
        Closed += TerminalWindow_Closed;
    }

    public void FocusCommandLine()
    {
        if (_isClosing)
            return;

        CommandInput.Focus();
        CommandInput.CaretIndex = CommandInput.Text?.Length ?? 0;
    }

    private async void TerminalWindow_Opened(object? sender, EventArgs e)
    {
        // Position on the same monitor as the main app, like the WPF terminal.
        // A Wayland compositor may intentionally override client-requested placement.
        _layoutManager.PlaceWindow(this, Owner as Window);

        _slideTransform.X = OpenStartOffset;
        await AnimateSlideAsync(OpenStartOffset, 0);
        FocusCommandLine();
    }

    private void Transcript_CollectionChanged(
        object? sender,
        NotifyCollectionChangedEventArgs e)
    {
        // Keep new output visible, matching the WPF terminal organiser's
        // scroll-to-bottom behaviour after each command response.
        Dispatcher.UIThread.Post(
            TerminalScrollViewer.ScrollToEnd,
            DispatcherPriority.Background);
    }

    private void TerminalWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not TerminalViewModel viewModel)
            return;

        if (_inputHandler.HandleKeyDown(
            e,
            viewModel.SubmitCurrentInput,
            viewModel.ClearInput))
        {
            e.Handled = true;
        }
    }

    private async void BeginAnimatedClose()
    {
        if (_isClosing)
            return;

        _isClosing = true;
        await AnimateSlideAsync(_slideTransform.X, CloseEndOffset);
        Close();
    }

    private async Task AnimateSlideAsync(double from, double to)
    {
        var stopwatch = Stopwatch.StartNew();
        double durationMilliseconds = AnimationDuration.TotalMilliseconds;

        while (stopwatch.Elapsed < AnimationDuration)
        {
            double progress = Math.Clamp(
                stopwatch.Elapsed.TotalMilliseconds / durationMilliseconds,
                0.0,
                1.0);
            double eased = 1.0 - Math.Pow(1.0 - progress, 3.0);
            _slideTransform.X = from + ((to - from) * eased);
            await Task.Delay(16);
        }

        _slideTransform.X = to;
    }

    private void TerminalWindow_Closed(object? sender, EventArgs e)
    {
        if (DataContext is TerminalViewModel viewModel)
        {
            viewModel.ExitRequested -= BeginAnimatedClose;
            viewModel.Transcript.CollectionChanged -= Transcript_CollectionChanged;
        }
    }
}
