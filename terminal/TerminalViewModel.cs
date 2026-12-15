using System;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace navigationshurely.terminal;

/// <summary>
/// MVVM presentation state for the admin terminal. The view only forwards
/// keyboard actions and runs visual transitions; command execution lives here
/// through TerminalCommandProcessor.
/// </summary>
public partial class TerminalViewModel : ObservableObject
{
    private const string WorkingDirectory = "/home";
    private readonly TerminalSession _session = new();
    private readonly TerminalCommandParser _parser = new();
    private readonly TerminalCommandProcessor _processor = new();

    [ObservableProperty]
    private string _inputText = string.Empty;

    public string Prompt => $"{WorkingDirectory} > ";
    public ObservableCollection<string> Transcript => _session.Transcript;

    public event Action? ExitRequested;

    public TerminalViewModel()
    {
        // The WPF terminal automatically printed this message on each fresh
        // terminal session. `neofetch` returns the exact same text on demand.
        _session.AddResponse(TerminalMessageCatalog.NeofetchMessage);
    }

    public void SubmitCurrentInput()
    {
        string submitted = InputText.Trim();
        InputText = string.Empty;

        if (submitted.Length == 0)
            return;

        _session.AddCommand(Prompt, submitted);
        TerminalCommand? command = _parser.Parse(submitted);
        TerminalCommandResult result = command is null
            ? new TerminalCommandResult()
            : _processor.Execute(command);

        if (!string.IsNullOrEmpty(result.Output))
            _session.AddResponse(result.Output);

        if (result.ExitRequested)
            ExitRequested?.Invoke();
    }

    public void ClearInput() => InputText = string.Empty;
}
