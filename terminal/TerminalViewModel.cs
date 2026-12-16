using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Media;
using navigationshurely.profiling;
using navigationshurely.security;
using navigationshurely.admininput;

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

    [ObservableProperty]
    private string _inputText = string.Empty;

    public string Prompt => $"{_librarian.WorkingDirectory()} > ";
    public bool IsSecretInput => _securitySession.IsPrompting;
    public string InputPrompt => IsSecretInput ? _securitySession.Prompt : Prompt;
    public char InputPasswordChar => IsSecretInput ? '●' : '\0';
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

    public TerminalViewModel(ProfileManager profiles, AdminSecurityService security)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _securitySession = new AdminSecuritySession(security ?? throw new ArgumentNullException(nameof(security)));
        _librarian = _profiles.Librarian;
        _processor = new Processor(_librarian, GetHistoryText);
        _completion = new TerminalCompletionProvider(_librarian);
        _librarian.ProfileChanged += OnProfileChanged;
        RefreshPalette();
        _processor.ExitTerminal += () => ExitRequested?.Invoke();
        _processor.ClearTerminal += _session.ClearTranscript;
        _processor.FreeMoveRequested += () => FreeMoveRequested?.Invoke();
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
        _historyIndex = -1;
        _historyDraft = string.Empty;

        if (_securitySession.IsPrompting)
        {
            _securitySession.Submit(rawInput);
            OnPropertyChanged(nameof(InputPrompt));
            OnPropertyChanged(nameof(InputPasswordChar));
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
    }

    public IReadOnlyList<string> GetCompletions(string text, int caret, out int replaceStart) =>
        _completion.GetCompletions(text, caret, out replaceStart);

    public void AddCompletionOutput(string value) => _session.AddResponse(value);

    private string GetHistoryText() => string.Join(Environment.NewLine, _history.Entries);

    private void OnSecurityPromptChanged()
    {
        OnPropertyChanged(nameof(IsSecretInput));
        OnPropertyChanged(nameof(InputPrompt));
        OnPropertyChanged(nameof(InputPasswordChar));
    }

    private void OnProfileChanged(Profile profile)
    {
        RefreshPalette();
        OnPropertyChanged(nameof(Prompt));
        OnPropertyChanged(nameof(InputPrompt));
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
