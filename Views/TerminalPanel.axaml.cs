using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using navigationshurely.admininput;
using navigationshurely.terminal;

namespace navigationshurely.Views;

/// <summary>
/// The admin terminal rendered inside MainWindow's scaled application surface.
/// It owns only presentation, focus, and animation; command execution remains
/// in TerminalViewModel and the terminal services.
/// </summary>
public partial class TerminalPanel : UserControl
{
    private static readonly TimeSpan AnimationDuration = TimeSpan.FromMilliseconds(500);
    private const double OpenStartOffset = 400;
    private const double CloseEndOffset = 900;

    private readonly TranslateTransform _slideTransform = new();
    private readonly AdminInputHandler _inputHandler = new();
    private TerminalViewModel? _viewModel;
    private bool _isClosing;
    private bool _needsNewSession = true;
    private int _animationVersion;

    /// <summary>Raised after a normal terminal close animation completes.</summary>
    public event Action? CloseAnimationCompleted;

    /// <summary>Raised after the terminal has slid away to hand input to freemove.</summary>
    public event Action? FreeMoveHideCompleted;

    public TerminalPanel()
    {
        InitializeComponent();
        // Do not inherit MainWindow's MainViewModel while the panel is idle;
        // each terminal session supplies its own TerminalViewModel on opening.
        DataContext = null;
        TerminalBorder.RenderTransform = _slideTransform;
        AddHandler(KeyDownEvent, TerminalPanel_KeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>Shows a fresh terminal session and slides it in from the right.</summary>
    public void OpenPanel(TerminalViewModel viewModel)
    {
        if (_isClosing)
        {
            // Reverse an in-progress transition. A normal exit starts a fresh
            // session; a freemove hand-off keeps its existing one.
            _isClosing = false;
            if (_needsNewSession || _viewModel is null)
            {
                StartNewSession(viewModel);
                _needsNewSession = false;
            }
            int animationVersion = ++_animationVersion;
            FocusCommandLine();
            _ = AnimateOpenAsync(_slideTransform.X, animationVersion);
            return;
        }

        if (IsVisible)
        {
            FocusCommandLine();
            return;
        }

        if (_needsNewSession || _viewModel is null)
        {
            StartNewSession(viewModel);
            _needsNewSession = false;
        }

        IsVisible = true;
        _slideTransform.X = OpenStartOffset;
        FocusCommandLine();

        int version = ++_animationVersion;
        _ = AnimateOpenAsync(OpenStartOffset, version);
    }

    public void ReleaseResources()
    {
        // Invalidates any animation still awaiting its next frame while the
        // owning MainWindow is being torn down.
        ++_animationVersion;

        if (_viewModel is not null)
        {
            _viewModel.ExitRequested -= BeginAnimatedClose;
            _viewModel.FreeMoveRequested -= BeginFreeMoveHide;
            _viewModel.Transcript.CollectionChanged -= Transcript_CollectionChanged;
            _viewModel.Dispose();
            _viewModel = null;
        }
        DataContext = null;
    }

    public void FocusCommandLine()
    {
        if (_isClosing || !IsVisible)
            return;

        CommandInput.Focus();
        CommandInput.CaretIndex = CommandInput.Text?.Length ?? 0;
    }

    private void StartNewSession(TerminalViewModel viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.ExitRequested -= BeginAnimatedClose;
            _viewModel.FreeMoveRequested -= BeginFreeMoveHide;
            _viewModel.Transcript.CollectionChanged -= Transcript_CollectionChanged;
            _viewModel.Dispose();
        }

        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _viewModel.ExitRequested += BeginAnimatedClose;
        _viewModel.FreeMoveRequested += BeginFreeMoveHide;
        _viewModel.Transcript.CollectionChanged += Transcript_CollectionChanged;
        DataContext = _viewModel;
    }

    private async Task AnimateOpenAsync(double from, int animationVersion)
    {
        await AnimateSlideAsync(from, 0, animationVersion);

        if (animationVersion == _animationVersion && IsVisible && !_isClosing)
            FocusCommandLine();
    }

    private void Transcript_CollectionChanged(
        object? sender,
        NotifyCollectionChangedEventArgs e)
    {
        // Keep new output visible, matching the former terminal window.
        Dispatcher.UIThread.Post(
            TerminalScrollViewer.ScrollToEnd,
            DispatcherPriority.Background);
    }

    private void TerminalPanel_KeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsVisible || _isClosing || _viewModel is null)
            return;

        if (_inputHandler.HandleKeyDown(e, CommandInput, _viewModel))
        {
            e.Handled = true;
        }
    }

    private async void BeginAnimatedClose()
    {
        if (_isClosing || !IsVisible)
            return;

        _isClosing = true;
        _needsNewSession = true;
        int animationVersion = ++_animationVersion;
        await AnimateSlideAsync(_slideTransform.X, CloseEndOffset, animationVersion);

        if (animationVersion != _animationVersion || !_isClosing)
            return;

        IsVisible = false;
        _isClosing = false;
        _needsNewSession = true;
        if (_viewModel is not null)
        {
            _viewModel.ExitRequested -= BeginAnimatedClose;
            _viewModel.FreeMoveRequested -= BeginFreeMoveHide;
            _viewModel.Transcript.CollectionChanged -= Transcript_CollectionChanged;
            _viewModel.Dispose();
            _viewModel = null;
        }
        DataContext = null;
        CloseAnimationCompleted?.Invoke();
    }

    private async void BeginFreeMoveHide()
    {
        if (_isClosing || !IsVisible || _viewModel is null)
            return;

        _isClosing = true;
        int animationVersion = ++_animationVersion;
        await AnimateSlideAsync(_slideTransform.X, CloseEndOffset, animationVersion);
        if (animationVersion != _animationVersion || !_isClosing)
            return;

        IsVisible = false;
        _isClosing = false;
        // Keep the same VM, transcript and history alive. Escape restores this
        // exact terminal session instead of silently starting a fresh one.
        FreeMoveHideCompleted?.Invoke();
    }

    public void RestoreAfterFreeMove()
    {
        if (_viewModel is null || IsVisible)
            return;
        _isClosing = false;
        IsVisible = true;
        _slideTransform.X = OpenStartOffset;
        int animationVersion = ++_animationVersion;
        _ = AnimateOpenAsync(OpenStartOffset, animationVersion);
    }

    private async Task AnimateSlideAsync(double from, double to, int animationVersion)
    {
        var stopwatch = Stopwatch.StartNew();
        double durationMilliseconds = AnimationDuration.TotalMilliseconds;

        while (stopwatch.Elapsed < AnimationDuration)
        {
            if (animationVersion != _animationVersion)
                return;

            double progress = Math.Clamp(
                stopwatch.Elapsed.TotalMilliseconds / durationMilliseconds,
                0.0,
                1.0);
            double eased = 1.0 - Math.Pow(1.0 - progress, 3.0);
            _slideTransform.X = from + ((to - from) * eased);
            await Task.Delay(16);
        }

        if (animationVersion == _animationVersion)
            _slideTransform.X = to;
    }
}
