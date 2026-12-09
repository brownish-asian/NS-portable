using System;
using System.Collections.Generic;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using navigationshurely.data;
using navigationshurely.normalinput;
using navigationshurely.normalmodels;

namespace navigationshurely.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private string backgroundImagePath = "Assets/dbw59.jpg";

    private readonly InputHandler _inputHandler;
    private readonly BibleDatabase _database;
    private readonly AliasCatalogue _aliasCatalogue;
    private readonly Navigator _navigator;

    [ObservableProperty]
    private string _titleText = "GENESIS 1:1";

    [ObservableProperty]
    private string _translationText = "ANG DATING BIBLIA";

    [ObservableProperty]
    private string _verseText = "Nang pasimula ay nilikha ng Dios ang langit at ang lupa";

    [ObservableProperty]
    private string _modeText = "Mode";

    [ObservableProperty]
    private string _bufferText = "buffer";

    public MainViewModel()
    {
        _aliasCatalogue = new AliasCatalogue();
        _inputHandler = new InputHandler(_aliasCatalogue);
        _database = BibleDatabase.Master(1);
        _navigator = new Navigator(_database, new Dictionary<int, VerseReference>(), 1, 1, 1, _aliasCatalogue);
    }

    public void HandleKeyPress(KeyEventArgs e)
    {
        EntireCommandStatus status = _inputHandler.ProcessKey(e);
        
        if (status == EntireCommandStatus.Valid)
        {
            Command? command = _inputHandler.GetCommand();

            if (command != null)
            {
                _navigator.ProcessCommand(command);
            }
        }
        InterfaceUpdate();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIncomplete))]
    [NotifyPropertyChangedFor(nameof(IsInvalid))]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    [NotifyPropertyChangedFor(nameof(IsValidSubtle))]
    private CommandVisualState _bufferState = CommandVisualState.Default;

    public bool IsIncomplete => BufferState == CommandVisualState.Incomplete;
    public bool IsInvalid => BufferState == CommandVisualState.Invalid;
    public bool IsValid => BufferState == CommandVisualState.Valid;
    public bool IsValidSubtle => BufferState == CommandVisualState.ValidSubtle;

    private void InterfaceUpdate()
    {
        Verse currentVerse = _navigator.CurrentVerse;
        // Use the generated PascalCase properties so the UI is notified!
        TitleText = currentVerse.ToString();
        VerseText = currentVerse.Text;
        TranslationText = _database.TranslationName().ToUpper();
        ModeText = _inputHandler.GetStateText();
        BufferText = _inputHandler.CommandInfo();
    }
}
