using System;
using System.Collections.Specialized;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using navigationshurely.admininput;
using navigationshurely.profiling;
using navigationshurely.terminal;

namespace navigationshurely.Views;

/// <summary>
/// The admin terminal rendered inside MainWindow's scaled application surface.
/// Presentation and platform integrations live here; command and file state
/// remain in the terminal/profile services.
/// </summary>
public partial class TerminalPanel : UserControl
{
    private static readonly TimeSpan AnimationDuration = TimeSpan.FromMilliseconds(500);
    private const double OpenStartOffset = 400;
    private const double CloseEndOffset = 900;

    private readonly TranslateTransform _slideTransform = new();
    private readonly AdminInputHandler _inputHandler = new();
    private TerminalViewModel? _viewModel;
    private VimEditorSession? _vimEditor;
    private VimMode? _lastVimMode;
    private bool _isClosing;
    private bool _needsNewSession = true;
    private int _animationVersion;

    /// <summary>Raised after a normal terminal close animation completes.</summary>
    public event Action? CloseAnimationCompleted;

    /// <summary>Raised after the terminal has slid away to hand input to freemove.</summary>
    public event Action? FreeMoveHideCompleted;

    /// <summary>Raised when a terminal command selects an image as the app background.</summary>
    public event Action<string>? BackgroundImageRequested;

    public TerminalPanel()
    {
        InitializeComponent();
        DataContext = null;
        TerminalBorder.RenderTransform = _slideTransform;

        // The shell line is rendered from separate prompt/text/caret visuals.
        // Editing is handled manually via these tunnel events.
        AddHandler(InputElement.KeyDownEvent, TerminalPanel_KeyDown, RoutingStrategies.Tunnel);
        AddHandler(InputElement.TextInputEvent, TerminalPanel_TextInput, RoutingStrategies.Tunnel);

        VimBuffer.AddHandler(InputElement.KeyDownEvent, VimBuffer_KeyDown, RoutingStrategies.Tunnel);
        VimBuffer.AddHandler(InputElement.TextInputEvent, VimBuffer_TextInput, RoutingStrategies.Tunnel);
        VimCommandInput.AddHandler(InputElement.KeyDownEvent, VimCommandInput_KeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>Shows a fresh terminal session and slides it in from the right.</summary>
    public void OpenPanel(TerminalViewModel viewModel)
    {
        if (_isClosing)
        {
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
        ++_animationVersion;
        ReleaseCurrentSession();
        DataContext = null;
    }

    public void FocusCommandLine()
    {
        if (_isClosing || !IsVisible || _vimEditor is not null)
            return;

        CommandInputDisplay.Focus();
        InputCaretVisual.BringIntoView();
    }

    private void StartNewSession(TerminalViewModel viewModel)
    {
        ReleaseCurrentSession();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _viewModel.ExitRequested += BeginAnimatedClose;
        _viewModel.FreeMoveRequested += BeginFreeMoveHide;
        _viewModel.VimRequested += OpenVimEditor;
        _viewModel.ImagePickRequested += OnImagePickRequested;
        _viewModel.ImagePasteRequested += OnImagePasteRequested;
        _viewModel.BackgroundImageRequested += OnBackgroundImageRequested;
        _viewModel.Transcript.CollectionChanged += Transcript_CollectionChanged;
        DataContext = _viewModel;
        UpdateCommandLine();
    }

    private void ReleaseCurrentSession()
    {
        if (_viewModel is null) return;
        _viewModel.ExitRequested -= BeginAnimatedClose;
        _viewModel.FreeMoveRequested -= BeginFreeMoveHide;
        _viewModel.VimRequested -= OpenVimEditor;
        _viewModel.ImagePickRequested -= OnImagePickRequested;
        _viewModel.ImagePasteRequested -= OnImagePasteRequested;
        _viewModel.BackgroundImageRequested -= OnBackgroundImageRequested;
        _viewModel.Transcript.CollectionChanged -= Transcript_CollectionChanged;
        _viewModel.Dispose();
        _viewModel = null;
        _vimEditor = null;
        _lastVimMode = null;
        VimLayout.IsVisible = false;
    }

    private async Task AnimateOpenAsync(double from, int animationVersion)
    {
        await AnimateSlideAsync(from, 0, animationVersion);
        if (animationVersion == _animationVersion && IsVisible && !_isClosing)
            FocusCommandLine();
    }

    private void Transcript_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(TerminalScrollViewer.ScrollToEnd, DispatcherPriority.Background);
        UpdateCommandLine();
    }

    private void UpdateCommandLine()
    {
        if (_viewModel is null || _vimEditor is not null) return;
        // The prompt, text before/after the insertion point, and caret are
        // separate visual elements. Bringing the caret into view gives the
        // single-line command area native horizontal scrolling without
        // delegating cursor/editing behaviour to a TextBox.
        Dispatcher.UIThread.Post(() => InputCaretVisual.BringIntoView(), DispatcherPriority.Background);
    }

    private void TerminalPanel_KeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsVisible || _isClosing || _viewModel is null || _vimEditor is not null)
            return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.V)
        {
            if (!_viewModel.IsSecretInput)
                _ = PasteTerminalTextAsync();
            e.Handled = true;
            return;
        }

        if (_inputHandler.HandleKeyDown(e, _viewModel))
        {
            e.Handled = true;
            UpdateCommandLine();
        }
    }

    private void TerminalPanel_TextInput(object? sender, TextInputEventArgs e)
    {
        if (!IsVisible || _isClosing || _viewModel is null || _vimEditor is not null)
            return;

        if (_inputHandler.HandleTextInput(e.Text, _viewModel))
        {
            e.Handled = true;
            UpdateCommandLine();
        }
    }

    private async Task PasteTerminalTextAsync()
    {
        try
        {
            IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null || _viewModel is null) return;
            string? text = await clipboard.TryGetTextAsync();
            if (!string.IsNullOrEmpty(text))
            {
                _viewModel.InsertInputText(text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' '));
                UpdateCommandLine();
            }
        }
        catch (Exception ex)
        {
            _viewModel?.AddExternalResponse($"clipboard: {ex.Message}");
        }
    }

    private void OpenVimEditor(string path, string content)
    {
        if (_vimEditor is not null || _viewModel is null)
            return;

        _vimEditor = new VimEditorSession(
            path,
            content,
            editedContent => _viewModel?.WriteVirtualFile(path, editedContent)
                ?? "vim: terminal session is no longer active.");

        VimLayout.IsVisible = true;
        _lastVimMode = null;
        UpdateVimDisplay();
    }

    private void UpdateVimDisplay()
    {
        if (_vimEditor is null) return;

        string text = _vimEditor.Text;
        if (!string.Equals(VimBuffer.Text, text, StringComparison.Ordinal))
            VimBuffer.Text = text;
        VimBuffer.CaretIndex = Math.Clamp(_vimEditor.CursorPosition, 0, text.Length);

        VimFileTitle.Text = _vimEditor.FilePath + (_vimEditor.IsModified ? " [+]" : string.Empty);
        VimModeText.Text = _vimEditor.Mode switch
        {
            VimMode.Normal => "-- NORMAL --",
            VimMode.Insert => "-- INSERT --",
            VimMode.CommandLine => "-- COMMAND --",
            VimMode.SearchPrompt => "-- SEARCH --",
            _ => string.Empty
        };

        string position = $"Ln {_vimEditor.LineNumber}, Col {_vimEditor.ColumnNumber}";
        VimStatusText.Text = string.IsNullOrWhiteSpace(_vimEditor.StatusMessage)
            ? position
            : $"{_vimEditor.StatusMessage}    {position}";

        bool promptMode = _vimEditor.Mode is VimMode.CommandLine or VimMode.SearchPrompt;
        VimCommandRow.IsVisible = promptMode;
        VimCommandPrefix.Text = _vimEditor.Mode == VimMode.SearchPrompt
            ? _vimEditor.SearchPromptPrefix
            : ":";

        if (_lastVimMode != _vimEditor.Mode)
        {
            if (promptMode)
            {
                VimCommandInput.Text = string.Empty;
                VimCommandInput.Focus();
            }
            else
            {
                VimBuffer.Focus();
            }
            _lastVimMode = _vimEditor.Mode;
        }
    }

    private void VimBuffer_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vimEditor is null) return;
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);

        if (control)
        {
            if (_vimEditor.IsWaitingForFindCharacter)
                _vimEditor.CancelPendingFind();
            if (e.Key == Key.R && _vimEditor.Mode == VimMode.Normal)
                _vimEditor.Redo();
            e.Handled = true;
            UpdateVimDisplay();
            return;
        }

        if (e.Key == Key.Escape)
        {
            _vimEditor.Escape();
            e.Handled = true;
            UpdateVimDisplay();
            return;
        }

        if (_vimEditor.Mode == VimMode.Insert)
        {
            switch (e.Key)
            {
                case Key.Enter: _vimEditor.InsertNewLine(); break;
                case Key.Back: _vimEditor.InsertBackspace(); break;
                case Key.Delete: _vimEditor.InsertDelete(); break;
                case Key.Tab: _vimEditor.InsertTab(); break;
                case Key.Left: _vimEditor.MoveInsertHorizontal(-1); break;
                case Key.Right: _vimEditor.MoveInsertHorizontal(1); break;
                case Key.Up: _vimEditor.MoveInsertVertical(-1); break;
                case Key.Down: _vimEditor.MoveInsertVertical(1); break;
                case Key.Home: _vimEditor.MoveInsertToLineStart(); break;
                case Key.End: _vimEditor.MoveInsertToLineEnd(); break;
                default: return;
            }
            e.Handled = true;
            UpdateVimDisplay();
            return;
        }

        if (_vimEditor.IsWaitingForFindCharacter &&
            e.Key is Key.Enter or Key.Tab or Key.Back or Key.Delete or
                Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)
        {
            _vimEditor.CancelPendingFind();
            e.Handled = true;
            UpdateVimDisplay();
            return;
        }

        switch (e.Key)
        {
            case Key.Left: _vimEditor.HandleNormalCharacter('h'); break;
            case Key.Down: _vimEditor.HandleNormalCharacter('j'); break;
            case Key.Up: _vimEditor.HandleNormalCharacter('k'); break;
            case Key.Right: _vimEditor.HandleNormalCharacter('l'); break;
            case Key.Home: _vimEditor.HandleNormalCharacter('0'); break;
            case Key.End: _vimEditor.HandleNormalCharacter('$'); break;
            case Key.Delete: _vimEditor.HandleNormalCharacter('x'); break;
            case Key.Enter:
            case Key.Tab:
            case Key.Back: break;
            default: return;
        }

        e.Handled = true;
        UpdateVimDisplay();
    }

    private void VimBuffer_TextInput(object? sender, TextInputEventArgs e)
    {
        if (_vimEditor is null || string.IsNullOrEmpty(e.Text)) return;

        if (_vimEditor.Mode == VimMode.Insert)
        {
            _vimEditor.InsertText(e.Text);
        }
        else if (_vimEditor.Mode == VimMode.Normal)
        {
            foreach (char character in e.Text)
                _vimEditor.HandleNormalCharacter(character);
        }
        e.Handled = true;
        UpdateVimDisplay();
    }

    private void VimCommandInput_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vimEditor is null) return;

        if (e.Key == Key.Escape)
        {
            _vimEditor.Escape();
            e.Handled = true;
            UpdateVimDisplay();
            return;
        }

        if (e.Key == Key.Enter)
        {
            bool shouldClose = _vimEditor.Mode == VimMode.CommandLine
                ? _vimEditor.ExecuteColonCommand(VimCommandInput.Text ?? string.Empty)
                : false;

            if (_vimEditor.Mode == VimMode.SearchPrompt)
                _vimEditor.ExecuteSearch(VimCommandInput.Text ?? string.Empty);

            e.Handled = true;
            if (shouldClose) CloseVimEditor();
            else UpdateVimDisplay();
        }
    }

    private void CloseVimEditor()
    {
        _vimEditor = null;
        _lastVimMode = null;
        VimLayout.IsVisible = false;
        VimBuffer.Text = string.Empty;
        VimCommandInput.Text = string.Empty;
        UpdateCommandLine();
        FocusCommandLine();
    }

    private async void OnImagePickRequested(string name, bool backgroundOnly)
    {
        if (_viewModel is null) return;
        try
        {
            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            IStorageProvider? storage = topLevel?.StorageProvider;
            if (storage is null || !storage.CanOpen)
            {
                _viewModel.AddExternalResponse("design image: this platform does not provide a file picker.");
                return;
            }

            IReadOnlyList<IStorageFile> selected = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = backgroundOnly ? "Choose profile background image" : "Import design image",
                AllowMultiple = false,
                FileTypeFilter = new[] { FilePickerFileTypes.ImageAll }
            });

            if (selected.Count == 0) return;
            Uri selectedPath = selected[0].Path;
            if (!selectedPath.IsFile)
            {
                _viewModel.AddExternalResponse("design image: the selected item is not a local file.");
                return;
            }

            string path = selectedPath.LocalPath;
            string response = backgroundOnly
                ? _viewModel.ImportBackgroundImage(path)
                : _viewModel.ImportImage(name, path);
            _viewModel.AddExternalResponse(response);
        }
        catch (Exception ex)
        {
            _viewModel?.AddExternalResponse($"design image: file picker failed: {ex.Message}");
        }
    }

    private async void OnImagePasteRequested(string name)
    {
        if (_viewModel is null) return;
        try
        {
            IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                _viewModel.AddExternalResponse("design image: clipboard access is unavailable.");
                return;
            }

            // Prefer image data, then a file item, then a text path. The
            // clipboard extension APIs use Avalonia's universal formats,
            // avoiding OS-specific Windows/macOS/Linux clipboard code.
            Bitmap? bitmap = await clipboard.TryGetBitmapAsync();
            if (bitmap is not null)
            {
                _viewModel.AddExternalResponse(_viewModel.ImportImageFromBitmap(name, bitmap));
                return;
            }

            var files = await clipboard.TryGetFilesAsync();
            IStorageItem? firstFile = files?.FirstOrDefault();
            if (firstFile is not null && firstFile.Path.IsFile && ImageAssetStore.IsImageFile(firstFile.Path.LocalPath))
            {
                _viewModel.AddExternalResponse(_viewModel.ImportImage(name, firstFile.Path.LocalPath));
                return;
            }

            string? text = await clipboard.TryGetTextAsync();
            string? textPath = GetClipboardImagePath(text);
            if (textPath is not null)
            {
                _viewModel.AddExternalResponse(_viewModel.ImportImage(name, textPath));
                return;
            }

            _viewModel.AddExternalResponse("design image: clipboard does not contain an image, image file, or valid image path.");
        }
        catch (Exception ex)
        {
            _viewModel?.AddExternalResponse($"design image: clipboard import failed: {ex.Message}");
        }
    }

    private static string? GetClipboardImagePath(string? clipboardText)
    {
        if (string.IsNullOrWhiteSpace(clipboardText)) return null;
        string candidate = clipboardText.Trim().Trim('"');
        if (Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) && uri.IsFile)
            candidate = uri.LocalPath;
        try
        {
            string fullPath = Path.GetFullPath(candidate);
            return File.Exists(fullPath) && ImageAssetStore.IsImageFile(fullPath) ? fullPath : null;
        }
        catch { return null; }
    }

    private void OnBackgroundImageRequested(string path) => BackgroundImageRequested?.Invoke(path);

    private async void BeginAnimatedClose()
    {
        if (_isClosing || !IsVisible) return;
        _isClosing = true;
        _needsNewSession = true;
        int animationVersion = ++_animationVersion;
        await AnimateSlideAsync(_slideTransform.X, CloseEndOffset, animationVersion);

        if (animationVersion != _animationVersion || !_isClosing) return;
        IsVisible = false;
        _isClosing = false;
        _needsNewSession = true;
        ReleaseCurrentSession();
        DataContext = null;
        CloseAnimationCompleted?.Invoke();
    }

    private async void BeginFreeMoveHide()
    {
        if (_isClosing || !IsVisible || _viewModel is null) return;
        _isClosing = true;
        int animationVersion = ++_animationVersion;
        await AnimateSlideAsync(_slideTransform.X, CloseEndOffset, animationVersion);
        if (animationVersion != _animationVersion || !_isClosing) return;

        IsVisible = false;
        _isClosing = false;
        FreeMoveHideCompleted?.Invoke();
    }

    public void RestoreAfterFreeMove()
    {
        if (_viewModel is null || IsVisible) return;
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
            if (animationVersion != _animationVersion) return;
            double progress = Math.Clamp(stopwatch.Elapsed.TotalMilliseconds / durationMilliseconds, 0.0, 1.0);
            double eased = 1.0 - Math.Pow(1.0 - progress, 3.0);
            _slideTransform.X = from + ((to - from) * eased);
            await Task.Delay(16);
        }

        if (animationVersion == _animationVersion)
            _slideTransform.X = to;
    }
}
