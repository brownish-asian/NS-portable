using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using navigationshurely.profiling;
using navigationshurely.security;
using navigationshurely.admininput;
using navigationshurely.keyboard;
using navigationshurely.click;

namespace navigationshurely.terminal;

/// <summary>MVVM presentation state for one terminal session.</summary>
public partial class TerminalViewModel : ObservableObject, IDisposable
{
    private readonly ProfileManager _profiles;
    private readonly Librarian _librarian;
    private readonly TerminalSession _session = new();
    private readonly TerminalHistory _history = new();
    private readonly Processor _processor;
    private readonly TerminalCompletionProvider _completion;
    private readonly AdminSecuritySession _securitySession;
    private int _historyIndex = -1;
    private string _historyDraft = string.Empty;
    private bool _disposed;
    private int _inputCursorPosition;

    [ObservableProperty]
    private string _inputText = string.Empty;

    public string Prompt => $"{_librarian.WorkingDirectory()} > ";
    public bool IsSecretInput => _securitySession.IsPrompting;
    // Keep the filesystem prompt visible during a security prompt, as in the
    // WPF terminal. The display is one continuous line rather than two controls.
    public string InputPrompt => IsSecretInput ? Prompt + _securitySession.Prompt : Prompt;
    public char InputPasswordChar => IsSecretInput ? '●' : '\0';
    public int InputCursorPosition => _inputCursorPosition;
    private string DisplayInputText => IsSecretInput ? new string('*', InputText.Length) : InputText;
    public string InputTextBeforeCursor => DisplayInputText[..Math.Clamp(_inputCursorPosition, 0, DisplayInputText.Length)];
    public string InputTextAfterCursor => DisplayInputText[Math.Clamp(_inputCursorPosition, 0, DisplayInputText.Length)..];
    public ObservableCollection<string> Transcript => _session.Transcript;

    // Profile-owned terminal palette. The shell UI binds to these rather than
    // reaching into the profile/filesystem model from XAML.
    public IBrush TerminalBackground { get; private set; } = Brush.Parse("#FF2E2E2E");
    public IBrush TerminalBorder { get; private set; } = Brush.Parse("#FF6B6B6A");
    public IBrush TerminalForeground { get; private set; } = Brushes.White;
    public IBrush TerminalAccent { get; private set; } = Brush.Parse("#FF54C8FF");
    public IBrush InputBackground { get; private set; } = Brushes.Transparent;
    public IBrush InputForeground { get; private set; } = Brushes.White;
    public IBrush InputCaret { get; private set; } = Brushes.White;
    public event Action? ExitRequested;
    public event Action? FreeMoveRequested;
    public event Action<string, string>? VimRequested;
    public event Action<string, bool>? ImagePickRequested;
    public event Action<string>? ImagePasteRequested;
    public event Action<string>? BackgroundImageRequested;
    public event Action<bool>? InstantSearchChanged;
    public event Action<bool>? ScrollWheelNavigationChanged;
    public event Action<int>? ScrollSpeedChanged;
    public event Action<bool>? AutomaticVerseFittingChanged;

    public TerminalViewModel(
        ProfileManager profiles,
        AdminSecurityService security,
        bool instantSearchEnabled = false,
        bool scrollWheelNavigationEnabled = false,
        Func<bool>? adminPrivilegeCheck = null,
        Func<int>? currentVerseReferenceProvider = null,
        Func<int, string>? verseReferenceFormatter = null,
        Func<string, int?>? aliasReferenceLookup = null,
        Func<int, string?>? aliasForVerseLookup = null,
        Action<string, int>? aliasAssignmentHandler = null,
        Action<string>? aliasRemovalHandler = null,
        int scrollSpeed = 1,
        KeyboardCommandService? keyboardCommandService = null,
        bool automaticVerseFittingEnabled = true,
        ClickConfigurationManager? clickConfigurationManager = null)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _securitySession = new AdminSecuritySession(security ?? throw new ArgumentNullException(nameof(security)));
        _librarian = _profiles.Librarian;
        _processor = new Processor(_librarian, GetHistoryText, keyboardCommandService, clickConfigurationManager)
        {
            InstantSearchEnabled = instantSearchEnabled,
            ScrollWheelNavigationEnabled = scrollWheelNavigationEnabled,
            ScrollSpeed = Math.Clamp(scrollSpeed, 1, 20),
            AutomaticVerseFittingEnabled = automaticVerseFittingEnabled,
            AdminPrivilegeCheck = adminPrivilegeCheck,
            CurrentVerseReferenceProvider = currentVerseReferenceProvider,
            VerseReferenceFormatter = verseReferenceFormatter,
            AliasReferenceLookup = aliasReferenceLookup,
            AliasForVerseLookup = aliasForVerseLookup,
            AliasAssignmentHandler = aliasAssignmentHandler,
            AliasRemovalHandler = aliasRemovalHandler
        };
        _completion = new TerminalCompletionProvider(_librarian);
        _librarian.ProfileChanged += OnProfileChanged;
        RefreshPalette();
        _processor.ExitTerminal += () => ExitRequested?.Invoke();
        _processor.ClearTerminal += _session.ClearTranscript;
        _processor.FreeMoveRequested += () => FreeMoveRequested?.Invoke();
        _processor.VimRequested += (path, content) => VimRequested?.Invoke(path, content);
        _processor.ImagePickRequested += (name, backgroundOnly) => ImagePickRequested?.Invoke(name, backgroundOnly);
        _processor.ImagePasteRequested += name => ImagePasteRequested?.Invoke(name);
        _processor.SetBackgroundRequested += path => BackgroundImageRequested?.Invoke(path);
        _processor.InstantSearchChanged += value => InstantSearchChanged?.Invoke(value);
        _processor.ScrollWheelNavigationChanged += value => ScrollWheelNavigationChanged?.Invoke(value);
        _processor.ScrollSpeedChanged += value => ScrollSpeedChanged?.Invoke(value);
        _processor.AutomaticVerseFittingChanged += value => AutomaticVerseFittingChanged?.Invoke(value);
        _processor.AdminSecurityCommandRequested += _securitySession.Begin;
        _securitySession.PromptChanged += OnSecurityPromptChanged;
        _securitySession.Response += _session.AddResponse;
        _securitySession.ExitRequested += () => ExitRequested?.Invoke();
        _session.AddResponse(TerminalMessageCatalog.NeofetchMessage);
        if (!string.IsNullOrWhiteSpace(_profiles.LoadWarning))
            _session.AddResponse($"Warning: {_profiles.LoadWarning}");
    }

    public void SubmitCurrentInput()
    {
        string rawInput = InputText;
        InputText = string.Empty;
        SetInputCursor(0);
        _historyIndex = -1;
        _historyDraft = string.Empty;

        if (_securitySession.IsPrompting)
        {
            _securitySession.Submit(rawInput);
            OnPropertyChanged(nameof(InputPrompt));
            OnPropertyChanged(nameof(InputPasswordChar));
            NotifyInputDisplayChanged();
            return;
        }

        string submitted = rawInput.Trim();
        if (submitted.Length == 0) return;

        _session.AddCommand(Prompt, submitted);
        _history.Add(submitted);
        TerminalCommandResult result = _processor.ProcessCommand(submitted);
        if (!string.IsNullOrEmpty(result.Output)) _session.AddResponse(result.Output);
        try { _profiles.Save(); }
        catch (Exception ex) { _session.AddResponse($"Warning: profile snapshot could not be saved: {ex.Message}"); }
        OnPropertyChanged(nameof(Prompt));
        OnPropertyChanged(nameof(InputPrompt));
        NotifyInputDisplayChanged();
    }

    public void ClearInput()
    {
        InputText = string.Empty;
        _historyIndex = -1;
        _historyDraft = string.Empty;
        if (_securitySession.IsPrompting)
            _securitySession.Cancel();
        OnPropertyChanged(nameof(InputPrompt));
        OnPropertyChanged(nameof(InputPasswordChar));
        NotifyInputDisplayChanged();
    }

    public void CancelSecretInput() => ClearInput();

    public void ClearTranscript() => _session.ClearTranscript();

    public void NavigateHistory(int direction)
    {
        if (_history.Entries.Count == 0) return;
        if (_historyIndex < 0) _historyDraft = InputText;
        int next = _historyIndex < 0 ? _history.Entries.Count - 1 : _historyIndex + direction;
        _historyIndex = Math.Clamp(next, 0, _history.Entries.Count);
        InputText = _historyIndex >= _history.Entries.Count ? _historyDraft : _history.Entries[_historyIndex];
        SetInputCursor(InputText.Length);
    }

    public IReadOnlyList<string> GetCompletions(string text, int caret, out int replaceStart) =>
        _completion.GetCompletions(text, caret, out replaceStart);

    public void AddCompletionOutput(string value) => _session.AddResponse(value);

    public void MoveInputCursor(int position) => SetInputCursor(position);

    public void InsertInputText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        string before = InputText;
        int cursor = Math.Clamp(_inputCursorPosition, 0, before.Length);
        InputText = before.Insert(cursor, text);
        SetInputCursor(cursor + text.Length);
    }

    public void DeleteInputBackward()
    {
        if (_inputCursorPosition <= 0 || InputText.Length == 0) return;
        int start = _inputCursorPosition - 1;
        InputText = InputText.Remove(start, 1);
        SetInputCursor(start);
    }

    public void DeleteInputForward()
    {
        if (_inputCursorPosition >= InputText.Length) return;
        InputText = InputText.Remove(_inputCursorPosition, 1);
        SetInputCursor(_inputCursorPosition);
    }

    public void DeleteInputToStart()
    {
        if (_inputCursorPosition <= 0) return;
        InputText = InputText[_inputCursorPosition..];
        SetInputCursor(0);
    }

    public void DeleteInputToEnd()
    {
        if (_inputCursorPosition >= InputText.Length) return;
        InputText = InputText[.._inputCursorPosition];
        SetInputCursor(_inputCursorPosition);
    }

    public void DeletePreviousInputWord()
    {
        int start = FindPreviousWordBoundary(InputText, _inputCursorPosition);
        if (start == _inputCursorPosition) return;
        InputText = InputText.Remove(start, _inputCursorPosition - start);
        SetInputCursor(start);
    }

    public void DeleteNextInputWord()
    {
        int end = FindNextWordBoundary(InputText, _inputCursorPosition);
        if (end == _inputCursorPosition) return;
        InputText = InputText.Remove(_inputCursorPosition, end - _inputCursorPosition);
        SetInputCursor(_inputCursorPosition);
    }

    public void MoveInputToPreviousWord() => SetInputCursor(FindPreviousWordBoundary(InputText, _inputCursorPosition));
    public void MoveInputToNextWord() => SetInputCursor(FindNextWordBoundary(InputText, _inputCursorPosition));

    public void ReplaceInputRange(int start, int end, string replacement)
    {
        start = Math.Clamp(start, 0, InputText.Length);
        end = Math.Clamp(end, start, InputText.Length);
        replacement ??= string.Empty;
        InputText = InputText[..start] + replacement + InputText[end..];
        SetInputCursor(start + replacement.Length);
    }

    public string WriteVirtualFile(string path, string content)
    {
        string result = _librarian.WriteFile(path, content);
        if (!string.IsNullOrEmpty(result)) return result;
        try { _profiles.Save(); }
        catch (Exception ex) { return $"write: content changed in memory but could not be saved: {ex.Message}"; }
        return string.Empty;
    }

    public string ImportImage(string name, string path)
    {
        string result = _processor.ImportImageDesign(name, path);
        SaveProfileSnapshot();
        return result;
    }

    public string ImportBackgroundImage(string path)
    {
        string result = _processor.ImportBackgroundImage(path);
        SaveProfileSnapshot();
        return result;
    }

    public string ImportImageFromBitmap(string name, Bitmap bitmap)
    {
        string? temporaryPath = null;
        try
        {
            temporaryPath = ImageAssetStore.SaveBitmap(bitmap, name + "_clipboard");
            return ImportImage(name, temporaryPath);
        }
        catch (Exception ex)
        {
            return $"design image: clipboard image could not be imported: {ex.Message}";
        }
        finally
        {
            if (temporaryPath is not null)
                ImageAssetStore.DeleteIfUnused(temporaryPath, _librarian.Children.OfType<Profile>());
        }
    }

    public void AddExternalResponse(string response)
    {
        if (!string.IsNullOrWhiteSpace(response)) _session.AddResponse(response);
    }

    private void SaveProfileSnapshot()
    {
        try { _profiles.Save(); }
        catch (Exception ex) { _session.AddResponse($"Warning: profile snapshot could not be saved: {ex.Message}"); }
    }

    partial void OnInputTextChanged(string value)
    {
        _inputCursorPosition = Math.Clamp(_inputCursorPosition, 0, value.Length);
        NotifyInputDisplayChanged();
    }

    private void SetInputCursor(int position)
    {
        int clamped = Math.Clamp(position, 0, InputText.Length);
        if (_inputCursorPosition == clamped) return;
        _inputCursorPosition = clamped;
        OnPropertyChanged(nameof(InputCursorPosition));
        OnPropertyChanged(nameof(InputTextBeforeCursor));
        OnPropertyChanged(nameof(InputTextAfterCursor));
    }

    private void NotifyInputDisplayChanged()
    {
        OnPropertyChanged(nameof(InputTextBeforeCursor));
        OnPropertyChanged(nameof(InputTextAfterCursor));
        OnPropertyChanged(nameof(InputCursorPosition));
    }

    private static int FindPreviousWordBoundary(string text, int cursor)
    {
        int index = Math.Clamp(cursor, 0, text.Length);
        while (index > 0 && char.IsWhiteSpace(text[index - 1])) index--;
        while (index > 0 && !char.IsWhiteSpace(text[index - 1])) index--;
        return index;
    }

    private static int FindNextWordBoundary(string text, int cursor)
    {
        int index = Math.Clamp(cursor, 0, text.Length);
        while (index < text.Length && !char.IsWhiteSpace(text[index])) index++;
        while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
        return index;
    }

    private string GetHistoryText() => string.Join(Environment.NewLine, _history.Entries);

    private void OnSecurityPromptChanged()
    {
        OnPropertyChanged(nameof(IsSecretInput));
        OnPropertyChanged(nameof(InputPrompt));
        OnPropertyChanged(nameof(InputPasswordChar));
        NotifyInputDisplayChanged();
    }

    private void OnProfileChanged(Profile profile)
    {
        RefreshPalette();
        OnPropertyChanged(nameof(Prompt));
        OnPropertyChanged(nameof(InputPrompt));
        NotifyInputDisplayChanged();
    }

    private void RefreshPalette()
    {
        Profile profile = _librarian.CurrentProfile;
        Config terminal = profile.GetControlConfig(UserInterface.Terminal);
        Config input = profile.GetControlConfig(UserInterface.EnterBox);

        TerminalBackground = ParseBrush(terminal.Background, TerminalBackground);
        TerminalBorder = ParseBrush(terminal.BorderBrush, TerminalBorder);
        TerminalForeground = ParseBrush(terminal.Foreground, TerminalForeground);
        TerminalAccent = ParseBrush(terminal.Accent, TerminalAccent);
        InputBackground = ParseBrush(input.Background, InputBackground);
        InputForeground = ParseBrush(input.Foreground, InputForeground);
        InputCaret = ParseBrush(input.Accent, InputCaret);

        OnPropertyChanged(nameof(TerminalBackground));
        OnPropertyChanged(nameof(TerminalBorder));
        OnPropertyChanged(nameof(TerminalForeground));
        OnPropertyChanged(nameof(TerminalAccent));
        OnPropertyChanged(nameof(InputBackground));
        OnPropertyChanged(nameof(InputForeground));
        OnPropertyChanged(nameof(InputCaret));
    }

    private static IBrush ParseBrush(string value, IBrush fallback)
    {
        try { return Brush.Parse(value); }
        catch { return fallback; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _librarian.ProfileChanged -= OnProfileChanged;
        _securitySession.PromptChanged -= OnSecurityPromptChanged;
    }
}
