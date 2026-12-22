using System;
using System.Linq;
using System.Collections.Generic;
using navigationshurely.normalmodels;
using navigationshurely.data;
using navigationshurely.keyboard;

namespace navigationshurely.normalinput
{
  public class Linguist
  {
    private State state;
    private ParseState parseState;
    private Command? command;
    private string commandBuffer = string.Empty;
    private string choiceCommandBuffer = string.Empty;
    private int quantifier = 0;
    private EntireCommandStatus validity;
    private State previousStateBeforeSearch;
    private int previousQuantifier = 1;
    private char? activeFilter;
    private string searchQuery = string.Empty;
    private string wholeQueryWithCommas;
    private string lastSubmittedSearch;
    private bool isAllowed;


    // Set only when a search is actually submitted with Enter. InputHandler
    // consumes this value once; it is deliberately separate from the
    // comma-serialized search configuration stored in Command.SearchText.
    private string commandString = string.Empty;
    private bool normalChoosingMode = true;
    private bool justANormalStateChange = false;

    // Choice mode is only keyboard-focusable after the current search
    // session has actually produced at least one result.
    private bool searchResultsAvailable;
    private readonly AliasCatalogue _aliasCatalog;
    private readonly ActionCatalog _actionCatalog;

    public event Action? AdminSession;
    public event Action? QuitRequested;
    public event Action<bool>? SearchUiVisibilityChanged;
    public event Action<bool>? ShowMarks;
    public event Action<bool>? PressEnterVisibilityChanged;


    public Linguist(AliasCatalogue _aliasCatalog, ActionCatalog? actionCatalog = null)
    {
      state = State.B;
      parseState = ParseState.Start;
      command = null;
      this._aliasCatalog = _aliasCatalog;
      _actionCatalog = actionCatalog ?? ActionCatalog.Default;
      isAllowed = false;
      validity = EntireCommandStatus.Incomplete;
      wholeQueryWithCommas = ",,,,,lt,os,mf";
      lastSubmittedSearch = wholeQueryWithCommas;
    }

    private static readonly Dictionary<string, int> BCommands = new()
    {
      ["ge"] = 1, //genesis
      ["x"] = 2, //exodo
      ["le"] = 3, //levitico
      ["bi"] = 4, //bilang
      ["de"] = 5, //deuteronomio
      ["su"] = 6, //josue
      ["uk"] = 7, //hukom
      ["ru"] = 8, //ruth
      ["is"] = 9, //I samuel
      ["ws"] = 10, // II samuel
      ["ih"] = 11, //I hari
      ["wh"] = 12, //II hari
      ["icr"] = 13, //I cronica
      ["wcr"] = 14, //II cronica
      ["ez"] = 15, //ezra
      ["ne"] = 16, //nehemias
      ["es"] = 17, //esther
      ["ob"] = 18, //job
      ["aw"] = 19, //awit
      ["wi"] = 20, //kawikaan
      ["ec"] = 21, //eclesiastes
      ["so"] = 22, //awit ng mga awit
      ["sa"] = 23, //isaias
      ["re"] = 24, //jeremias
      ["y"] = 25, //panaghoy
      ["ek"] = 26, //ezekiel
      ["da"] = 27, //daniel
      ["os"] = 28, //oseas
      ["oe"] = 29, //joel
      ["am"] = 30, //amos
      ["ba"] = 31, //obadias
      ["on"] = 32, //jonas
      ["mi"] = 33, //mikas
      ["na"] = 34, //nahum
      ["ha"] = 35, //habacuc
      ["ze"] = 36, //zefanias
      ["ag"] = 37, //hagai
      ["za"] = 38, //zacarias
      ["mal"] = 39, //malakias
      ["mat"] = 40, //mateo
      ["mar"] = 41, //marcos
      ["lu"] = 42, //lucas
      ["ua"] = 43, //juan
      ["gw"] = 44, //gawa
      ["ro"] = 45, //roma
      ["ico"] = 46, //I corinto
      ["wco"] = 47, //II corinto
      ["ga"] = 48, //galacia
      ["ef"] = 49, //efeso
      ["fp"] = 50, //filipos
      ["ls"] = 51, //colosas
      ["its"] = 52, //I tesalonica
      ["wts"] = 53, //II tesalonica
      ["itm"] = 54, //I timoteo
      ["wtm"] = 55, //II timoteo
      ["ti"] = 56, //tito
      ["fm"] = 57, //filemon
      ["he"] = 58, //hebreo
      ["sn"] = 59, //santiago
      ["p"] = 60, //I pedro
      ["wp"] = 61, //II pedro
      ["iua"] = 62, //I juan
      ["wua"] = 63, //II juan
      ["tua"] = 64, //III juan
      ["ud"] = 65, //judas
      ["ap"] = 66 //apocalipsis
    };

    public Dictionary<string, int> LinguistBookAliases => BCommands;

    private static readonly HashSet<string> BPrefixes = BuildPrefixes();

    private static HashSet<string> BuildPrefixes()
    {
      var prefixes = new HashSet<string>();

      foreach (var command in BCommands.Keys)
      {
        for (int i = 1; i < command.Length; i++)
        {
          prefixes.Add(command[..i]);
        }
      }

      return prefixes;
    }

    public string? AliasSuggestionPrefix()
    {
      // Suggestions are only relevant in semicolon mode.
      if (state != State.S)
        return null;

      // Don't show suggestions for invalid input.
      if (validity == EntireCommandStatus.Invalid)
        return null;

      // Suggestions are also useful after the first `y`: that character
      // starts the copy-command prefix, but may still be continued as a
      // verse alias when the next character is not y/s/v.
      if (parseState != ParseState.ReadingSemicolonAlias &&
          parseState != ParseState.CopyingSomething)
        return null;

      // Safety check: never search using an empty prefix.
      if (string.IsNullOrEmpty(commandBuffer))
        return null;

      return commandBuffer;
    }

    public string? BookAliasSuggestionPrefix()
    {
      // Book suggestions are available whenever BOOK mode is idle.
      if (state != State.B)
        return null;

      // When the parser is waiting for a command, show every book.
      if (parseState == ParseState.Start)
        return string.Empty;

      // Don't display suggestions for invalid unfinished input.
      if (validity == EntireCommandStatus.Invalid)
        return null;

      // Only filter suggestions while typing a possible book alias.
      if (parseState != ParseState.ReadingBookAlias)
        return null;

      if (string.IsNullOrEmpty(commandBuffer) ||
          !BPrefixes.Contains(commandBuffer))
      {
        return null;
      }

      return commandBuffer;
    }

    public List<KeyValuePair<string, int>> GetBookAliasSuggestions(string prefix)
{
    return BCommands
        .Where(pair => pair.Key.StartsWith(
            prefix,
            StringComparison.Ordinal))
        .OrderBy(pair => pair.Value)
        .ToList();
}


public List<KeyValuePair<char, int>> GetMovementQuantifierOptions()
{
    return _actionCatalog.GetMovementQuantifierOptions(parseState == ParseState.Start).ToList();
}

    private enum ParseState
    {
      Start,
      ReadingQuantifier,
      ReadingBookAlias,
      ReadingSemicolonAlias,
      SettingMark,
      TeleportingToMark,
      CopyingSomething,
      FilterDeciding,
      FilterBookAlias,
      FilterQuantifier,
    }

    private void AddCharToCommandInfo(char k)
    {
      switch (k)
      {
        case '\b':
          break;
        case '\t':
          commandString += "[Tab]";
          break;
        case InputKeyTokens.ShiftTab:
          commandString += "Shift+[Tab]";
          break;
        case '\n':
          commandString += "[Enter]";
          break;
        case InputKeyTokens.Escape:
          commandString += "Esc.";
          break;
        case InputKeyTokens.CtrlD:
          commandString += "Ctrl+D";
          break;
        case InputKeyTokens.CtrlU:
          commandString += "Ctrl+U";
          break;
        case InputKeyTokens.CtrlF:
          commandString += "Ctrl+F";
          break;
        case InputKeyTokens.CtrlB:
          commandString += "Ctrl+B";
          break;
        case InputKeyTokens.CtrlBackspace:
          commandString += "Ctrl+Backspace";
          break;
        case InputKeyTokens.CtrlQ:
          commandString += "Ctrl+Q";
          break;
        default:
          commandString += k;
          break;
      }
    }
    public EntireCommandStatus Feed(char k)
    {
      AddCharToCommandInfo(k);

      // Search retains its existing character-oriented parser. Main-window
      // navigation commands are resolved separately through FeedAction.
      if (state == State.Query || state == State.Filter || state == State.Choice)
      {
        return Search(k);
      }

      // The character after the apostrophe is a user-defined mark identifier,
      // not another keyboard shortcut. It deliberately remains ordinary text.
      if (parseState == ParseState.TeleportingToMark)
      {
        command = new Command { Mode = State.S, Quantity = -1 * (int)k, Direction = Direct.Absolute };
        ShowMarks?.Invoke(false);
        validity = EntireCommandStatus.Valid;
        return validity;
      }

      // Space is an action-driven movement terminator in Chapter/Verse mode.
      // If no such binding resolved, retain the old invalid-input result.
      if (k == ' ')
        return NotValid();

      if (state == State.B)
      {
        commandBuffer += k;

        if (BCommands.TryGetValue(commandBuffer, out int position))
        {
          command = new Command { Mode = State.B, Quantity = position, Direction = Direct.Absolute };
          commandBuffer = string.Empty;
          parseState = ParseState.Start;
          validity = EntireCommandStatus.Valid;
          return validity;
        }

        if (BPrefixes.Contains(commandBuffer))
        {
          parseState = ParseState.ReadingBookAlias;
          validity = EntireCommandStatus.Incomplete;
          return validity;
        }

        return NotValid();
      }

      if (state == State.S)
      {
        if (parseState == ParseState.SettingMark)
        {
          commandBuffer += k;
          command = new Command { Mode = state, Quantity = (int)k, Direction = Direct.Absolute };
          validity = EntireCommandStatus.Valid;
          return validity;
        }

        if (parseState == ParseState.CopyingSomething)
        {
          // The clipboard selectors are semantic actions. Any other typed
          // character continues the reserved y-prefix as a normal verse alias.
          commandBuffer += k;
          if (_aliasCatalog.TryResolve(commandBuffer, out int yAliasPosition))
          {
            command = new Command
            {
              Mode = State.S,
              Quantity = yAliasPosition,
              Direction = Direct.Absolute
            };
            commandBuffer = string.Empty;
            parseState = ParseState.Start;
            validity = EntireCommandStatus.Valid;
            return validity;
          }

          if (_aliasCatalog.IsPrefix(commandBuffer))
          {
            parseState = ParseState.ReadingSemicolonAlias;
            validity = EntireCommandStatus.Incomplete;
            return validity;
          }

          return NotValid();
        }

        commandBuffer += k;

        if (_aliasCatalog.TryResolve(commandBuffer, out int aliasPosition))
        {
          command = new Command
          {
            Mode = State.S,
            Quantity = aliasPosition,
            Direction = Direct.Absolute
          };

          commandBuffer = string.Empty;
          parseState = ParseState.Start;
          validity = EntireCommandStatus.Valid;
          return validity;
        }

        if (_aliasCatalog.IsPrefix(commandBuffer))
        {
          parseState = ParseState.ReadingSemicolonAlias;
          validity = EntireCommandStatus.Incomplete;
          return validity;
        }

        return NotValid();
      }

      if (state == State.C || state == State.V)
        return FeedMovement(k);

      return NotValid();
    }

    /// <summary>
    /// Applies a semantic keyboard action after the physical gesture has been
    /// resolved in the current parser context. Text entered by the user must
    /// continue to use Feed(char).
    /// </summary>
    public EntireCommandStatus FeedAction(
        ActionId actionId,
        char displayToken = '\0',
        string? displayFallback = null)
    {
      if (displayToken != '\0')
        AddCharToCommandInfo(displayToken);
      else if (!string.IsNullOrEmpty(displayFallback))
        commandString += displayFallback;

      if (actionId.Value == ActionIds.Quit)
      {
        validity = EntireCommandStatus.Valid;
        QuitRequested?.Invoke();
        return validity;
      }

      if (ActionIds.TryGetQuantifierValue(actionId, out int quantity, out bool fast))
        return FeedQuantifierAction(quantity, fast);

      switch (actionId.Value)
      {
        case ActionIds.ModeBook:
          return (state is State.C or State.V or State.S) && parseState == ParseState.Start
            ? SwitchNavigationMode(State.B)
            : NotValid();
        case ActionIds.ModeChapter:
          return SwitchNavigationMode(State.C);
        case ActionIds.ModeVerse:
          return SwitchNavigationMode(State.V);
        case ActionIds.ModeSemicolon:
          return SwitchNavigationMode(State.S);
        case ActionIds.ModeSearch:
          if (!IsNormalParserAtStart())
            return NotValid();
          commandBuffer = string.Empty;
          BeginSearchMode();
          validity = EntireCommandStatus.Valid;
          return validity;

        case ActionIds.MoveDown:
          return CompleteDirectionalAction(Direct.Down);
        case ActionIds.MoveUp:
          return CompleteDirectionalAction(Direct.Up);
        case ActionIds.MoveAbsolute:
          if ((state == State.C || state == State.V) && parseState == ParseState.ReadingQuantifier)
            return CompleteMovement(Direct.Absolute);
          return NotValid();
        case ActionIds.RepeatPreviousMovement:
          if ((state == State.C || state == State.V) && parseState == ParseState.Start)
          {
            quantifier = previousQuantifier;
            return CompleteMovement(Direct.Absolute);
          }
          return NotValid();

        case ActionIds.MarkTeleportPrefix:
          if (state == State.Query || state == State.Filter || state == State.Choice ||
              parseState == ParseState.TeleportingToMark)
            return NotValid();
          ShowMarks?.Invoke(true);
          parseState = ParseState.TeleportingToMark;
          validity = EntireCommandStatus.Incomplete;
          return validity;

        case ActionIds.MarkSetPrefix:
          if (state != State.S || parseState != ParseState.Start)
            return NotValid();
          parseState = ParseState.SettingMark;
          validity = EntireCommandStatus.Incomplete;
          return validity;

        case ActionIds.HistoryPrevious:
          if (state == State.S && parseState == ParseState.Start)
            return HistoryCommands(Direct.Up);
          return NotValid();
        case ActionIds.HistoryNext:
          if (state == State.S && parseState == ParseState.Start)
            return HistoryCommands(Direct.Down);
          return NotValid();
        case ActionIds.TranslationToggle:
          return state == State.S && parseState == ParseState.Start
            ? TranslationChange()
            : NotValid();
        case ActionIds.UiToggle:
          return state == State.S && parseState == ParseState.Start
            ? ToggleUI()
            : NotValid();
        case ActionIds.HelpOpen:
          return state == State.S && parseState == ParseState.Start
            ? HelpWasRequested()
            : NotValid();
        case ActionIds.BackgroundNext:
          return state == State.S && parseState == ParseState.Start
            ? BackgroundChange(Direct.Up)
            : NotValid();
        case ActionIds.BackgroundPrevious:
          return state == State.S && parseState == ParseState.Start
            ? BackgroundChange(Direct.Down)
            : NotValid();
        case ActionIds.InterfaceToggle:
          return state == State.S && parseState == ParseState.Start
            ? InterfaceChange()
            : NotValid();

        case ActionIds.ClipboardPrefix:
          if (state != State.S || parseState != ParseState.Start)
            return NotValid();
          commandBuffer = "y";
          parseState = ParseState.CopyingSomething;
          validity = EntireCommandStatus.Incomplete;
          return validity;
        case ActionIds.ClipboardCopyAll:
          return state == State.S && parseState == ParseState.CopyingSomething
            ? CopyAll()
            : NotValid();
        case ActionIds.ClipboardCopyTitle:
          return state == State.S && parseState == ParseState.CopyingSomething
            ? CopyTheTitle()
            : NotValid();
        case ActionIds.ClipboardCopyVerse:
          return state == State.S && parseState == ParseState.CopyingSomething
            ? CopyTheVerse()
            : NotValid();

        case ActionIds.InputBackspace:
          if (state == State.B && parseState == ParseState.ReadingBookAlias)
            return BackspaceBookAlias(false);
          if (state == State.S &&
              parseState is ParseState.ReadingSemicolonAlias or ParseState.CopyingSomething)
            return BackspaceSemicolonAlias(false);
          return NotValid();
        case ActionIds.InputDeletePreviousWord:
          if (state == State.B && parseState == ParseState.ReadingBookAlias)
            return BackspaceBookAlias(true);
          if (state == State.S &&
              parseState is ParseState.ReadingSemicolonAlias or ParseState.CopyingSomething)
            return BackspaceSemicolonAlias(true);
          return NotValid();

        default:
          return NotValid();
      }
    }

    private bool IsNormalParserAtStart() =>
      (state is State.B or State.C or State.V or State.S) && parseState == ParseState.Start;

    private EntireCommandStatus SwitchNavigationMode(State target)
    {
      if (!IsNormalParserAtStart())
        return NotValid();

      commandBuffer = string.Empty;
      state = target;
      justANormalStateChange = true;
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private EntireCommandStatus CompleteDirectionalAction(Direct direction)
    {
      bool bookMovement = state == State.B && parseState == ParseState.Start;
      bool chapterOrVerseMovement =
        (state == State.C || state == State.V) &&
        parseState is ParseState.Start or ParseState.ReadingQuantifier;

      if (!bookMovement && !chapterOrVerseMovement)
        return NotValid();

      if (bookMovement)
        commandBuffer = string.Empty;

      if (quantifier == 0)
        quantifier = 1;

      return CompleteMovement(direction);
    }

    private EntireCommandStatus FeedQuantifierAction(int digitOrQuantity, bool fast)
    {
      if (state != State.C && state != State.V)
        return NotValid();

      if (fast)
      {
        if (parseState != ParseState.Start)
          return NotValid();

        quantifier = digitOrQuantity;
        previousQuantifier = digitOrQuantity;
        return CompleteMovement(Direct.Absolute);
      }

      if (parseState is not (ParseState.Start or ParseState.ReadingQuantifier))
        return NotValid();

      quantifier = (quantifier * 10) + digitOrQuantity;
      if (quantifier > 1000)
        return NotValid();

      previousQuantifier = quantifier;
      parseState = ParseState.ReadingQuantifier;
      validity = EntireCommandStatus.Incomplete;
      return validity;
    }

    public void ResetCommand()
    {
      parseState = ParseState.Start;
      quantifier = 0;
      this.command = null;
      commandBuffer = "";
    }

    // Called when a user chooses a suggestion from the right-hand list.
    // This also clears the visible unfinished command, without changing the mode.
    public void ClearSuggestionInput()
    {
      ResetCommand();
      commandString = string.Empty;
      validity = EntireCommandStatus.Valid;
      justANormalStateChange = false;
    }


    public string ModeString()
    {
      if (state == State.B) return "BOOK Mode";
      else if (state == State.S) return "SEMI-COLON Mode";
      else if (state == State.C) return "CHAPTER Mode";
      else if (state == State.V) return "VERSE Mode";
      else if (state == State.Filter) return "SEARCH: FILTER mode";
      else if (state == State.Query) return "SEARCH: QUERY mode";
      else if (state == State.Choice)
      {
        if (normalChoosingMode)
        {
          return "SEARCH: CHOICE mode";
        }
        else
        {
          return "SEARCH: ABSOLUTE PATH mode";
        }
      }
      else return "Random mode";
    }

    public State getState()
    {
      return state;
    }

    /// <summary>
    /// Exposes the effective parser context needed for physical-key
    /// resolution without exposing the private ParseState implementation.
    /// </summary>
    public Context GetKeyboardContext()
    {
      if (parseState == ParseState.TeleportingToMark)
        return Context.MainMarkTeleportPending;

      return state switch
      {
        State.B => parseState == ParseState.Start
          ? Context.MainBookStart
          : Context.MainBookAlias,

        State.C => parseState == ParseState.ReadingQuantifier
          ? Context.MainChapterQuantifier
          : Context.MainChapterStart,

        State.V => parseState == ParseState.ReadingQuantifier
          ? Context.MainVerseQuantifier
          : Context.MainVerseStart,

        State.S => parseState switch
        {
          ParseState.Start => Context.MainSemicolonStart,
          ParseState.ReadingSemicolonAlias => Context.MainSemicolonAlias,
          ParseState.CopyingSomething => Context.MainSemicolonCopyPending,
          ParseState.SettingMark => Context.MainSemicolonMarkPending,
          _ => Context.MainSemicolonAlias
        },

        State.Query => Context.SearchQuery,

        State.Filter => parseState switch
        {
          ParseState.FilterBookAlias => Context.SearchFilterBook,
          ParseState.FilterQuantifier => Context.SearchFilterQuantifier,
          ParseState.FilterDeciding => activeFilter switch
          {
            't' => Context.SearchFilterTestamentDecision,
            'l' => Context.SearchFilterLanguageDecision,
            'o' => Context.SearchFilterOrderDecision,
            'm' => Context.SearchFilterMatchCaseDecision,
            _ => Context.SearchFilterStart
          },
          _ => Context.SearchFilterStart
        },

        State.Choice when !normalChoosingMode => Context.SearchAbsolutePath,
        State.Choice when parseState == ParseState.ReadingQuantifier => Context.SearchChoiceQuantifier,
        State.Choice when parseState == ParseState.FilterBookAlias => Context.SearchChoicePrefixPending,
        State.Choice => Context.SearchChoiceStart,

        _ => Context.MainBookStart
      };
    }


    private EntireCommandStatus BackgroundChange(Direct direction)
    {
      if (direction == Direct.Up)
      {
        command = new Command { Mode = state, Direction = Direct.Absolute, Quantity = 700 };
      }
      else
      {
        command = new Command { Mode = state, Direction = Direct.Absolute, Quantity = 800 };
      }
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private EntireCommandStatus BackspaceBookAlias(bool controlHeld)
    {
      if (controlHeld)
      {
        // Ctrl+Backspace clears the entire unfinished alias.
        commandBuffer = string.Empty;
        parseState = ParseState.Start;
        commandString = string.Empty;

        validity = EntireCommandStatus.Incomplete;
        return validity;
      }

      // Remove the last character.
      if (commandBuffer.Length > 0)
        commandBuffer = commandBuffer[..^1];

      // Keep the displayed command synchronized with the input.
      if (commandString.Length > 0)
        commandString = commandString[..^1];

      if (commandBuffer.Length == 0)
      {
        parseState = ParseState.Start;
      }
      else if (BPrefixes.Contains(commandBuffer))
      {
        // The shortened prefix is still a valid book prefix.
        parseState = ParseState.ReadingBookAlias;
      }
      else
      {
        // Defensive recovery.
        commandBuffer = string.Empty;
        parseState = ParseState.Start;
        commandString = string.Empty;
      }

      validity = EntireCommandStatus.Incomplete;
      return validity;
    }

    private EntireCommandStatus BackspaceSemicolonAlias(bool controlHeld)
    {
      if (controlHeld)
      {
        commandBuffer = string.Empty;
        parseState = ParseState.Start;
        commandString = string.Empty;
        validity = EntireCommandStatus.Incomplete;
        return validity;
      }
      if (commandBuffer.Length > 0)
        commandBuffer = commandBuffer[..^1];

      // The command display is built as the user types the alias, so
      // keep it in step with the editable alias buffer.
      if (commandString.Length > 0)
        commandString = commandString[..^1];

      if (commandBuffer.Length == 0)
      {
        parseState = ParseState.Start;
      }
      else if (_aliasCatalog.IsPrefix(commandBuffer))
      {
        // Keep alias-suggestion mode active for the shortened prefix.
        parseState = ParseState.ReadingSemicolonAlias;
      }
      else
      {
        // Defensive recovery if the catalogue/parser ever disagree.
        commandBuffer = string.Empty;
        parseState = ParseState.Start;
        commandString = string.Empty;
      }

      validity = EntireCommandStatus.Incomplete;
      return validity;
    }

    private EntireCommandStatus Search(char k)
    {
      // A new search session is exited independently of parser details.
      if (k == '/')
      {
        ExitSearchMode();
        return validity;
      }

      // Do not let an untouched search session enter Filter mode. It is
      // still possible to run a filter-only search once at least one
      // actual search criterion has been supplied, but an entirely
      // empty draft should remain in Query mode until the user adds one.
      // Handle both Tab directions because either can otherwise move
      // Query -> Filter when no results are available.
      if ((k == '\t' || k == InputKeyTokens.ShiftTab) &&
          state == State.Query &&
          !HasSearchCriteria())
      {
        commandString = "/" + searchQuery;
        validity = EntireCommandStatus.Valid;
        NotifySearchDraftVisibilityChanged();
        return validity;
      }

      // Moving focus away from a half-entered filter cancels that
      // unfinished token rather than carrying filter parser state into
      // Query or Results mode. Completed filters remain untouched.
      if ((k == '\t' || k == InputKeyTokens.ShiftTab) &&
          state == State.Filter &&
          (parseState != ParseState.Start || activeFilter != null))
      {
        parseState = ParseState.Start;
        commandBuffer = string.Empty;
        quantifier = 0;
        activeFilter = null;
        commandString = string.Empty;
        NotifySearchDraftVisibilityChanged();
      }

      // Tab cycles through only useful views. Before a search has
      // returned results, Choice is omitted from the cycle entirely.
      if (k == '\t')
      {
        justANormalStateChange = true;
        commandString = string.Empty;
        state = state switch
        {
          State.Query => State.Filter,
          State.Filter => HasCurrentSearchResults ? State.Choice : State.Query,
          State.Choice => State.Query,
          _ => State.Query
        };

        if (state == State.Query)
          EnterQueryState();
        else
          NotifySearchDraftVisibilityChanged();

        validity = EntireCommandStatus.Valid;
        return validity;
      }

      // Shift+Tab follows the same available-view rules in reverse.
      if (k == InputKeyTokens.ShiftTab)
      {
        commandString = string.Empty;
        justANormalStateChange = true;
        state = state switch
        {
          State.Filter => State.Query,
          State.Choice => State.Filter,
          State.Query => HasCurrentSearchResults ? State.Choice : State.Filter,
          _ => State.Query
        };

        if (state == State.Query)
          EnterQueryState();
        else
          NotifySearchDraftVisibilityChanged();

        validity = EntireCommandStatus.Valid;
        return validity;
      }

      //query state
      if (state == State.Query)
      {
        commandString = "/" + searchQuery;
        if (k == '\n')
        {
          // Query text is already synchronized with the draft.
          // Enter submits the draft only when it contains an actual
          // search target. This prevents an empty initial query from
          // accidentally asking the database for every verse.
          if (!HasSearchCriteria())
          {
            commandString = string.Empty;
            validity = EntireCommandStatus.Valid;
            NotifySearchDraftVisibilityChanged();
            return validity;
          }
          isAllowed = state == State.Query && string.Equals(searchQuery, "sudo -i");
          state = State.Filter;
          commandString = string.Empty;
          return ShipOutProperSearchCommand();
        }
        else if (k == '\b')
        {
          // Backspace is harmless when the query is already empty.
          if (searchQuery.Length > 0)
            searchQuery = searchQuery[..^1];

          SyncQueryIntoSearchDraft();
          commandString = "/" + searchQuery;
          validity = EntireCommandStatus.Incomplete;
          return validity;
        }
        else if (k == InputKeyTokens.CtrlBackspace)
        {
          // Ctrl+Backspace removes the previous word. This is also
          // safe when the query is empty or contains only spaces.
          searchQuery = DeletePreviousWord(searchQuery);

          SyncQueryIntoSearchDraft();
          commandString = "/" + searchQuery;
          validity = EntireCommandStatus.Incomplete;
          return validity;
        }
        else if (IsPrivateUseInputToken(k) || k == InputKeyTokens.Escape)
        {
          validity = EntireCommandStatus.Invalid;
          return validity;
        }
        else
        {
          searchQuery += k;
          SyncQueryIntoSearchDraft();
          commandString = "/" + searchQuery;
          validity = EntireCommandStatus.Incomplete;
          return validity;
        }
      }

      //filter state
      else if (state == State.Filter)
      {
        if (k == '\n')
        {
          // Do not submit while a filter value is half-entered.
          if (parseState != ParseState.Start || activeFilter != null)
          {
            validity = EntireCommandStatus.Incomplete;
            return validity;
          }

          if (!HasSearchCriteria())
          {
            validity = EntireCommandStatus.Valid;
            NotifySearchDraftVisibilityChanged();
            return validity;
          }

          return ShipOutProperSearchCommand();
        }
        //choosing which filter the user wants to change
        if (parseState == ParseState.Start && activeFilter == null)
        {
          switch (k)
          {
            case 'b':
              parseState = ParseState.FilterBookAlias;
              activeFilter = k;
              break;
            case 'c':
            case 'v':
              parseState = ParseState.FilterQuantifier;
              activeFilter = k;
              break;
            case 't':
            case 'l':
            case 'o':
            case 'm':
              parseState = ParseState.FilterDeciding;
              activeFilter = k;
              break;
            default:
              return NotValid();
          }
          validity = EntireCommandStatus.Incomplete;
          NotifySearchDraftVisibilityChanged();
          return validity;
        }

        //actually editing the filter now
        else if (activeFilter is char filter)
        {
          if (parseState == ParseState.FilterBookAlias)
          {
            if (k == ' ')
            {
              AddFilter("b", " ", true);
              validity = EntireCommandStatus.Valid;
              return validity;
            }
            commandBuffer += k;

            if (BCommands.TryGetValue(commandBuffer, out int position))
            {
              //adding and/or replacing book filter
              string filterOption = position.ToString();
              AddFilter("b", filterOption, false);

              commandBuffer = "";
              parseState = ParseState.Start;
              validity = EntireCommandStatus.Valid;
              return validity;
            }

            if (BPrefixes.Contains(commandBuffer))
            {
              validity = EntireCommandStatus.Incomplete;
              return validity;
            }
            activeFilter = null;
            return NotValid();
          }
          else if (parseState == ParseState.FilterQuantifier)
          {
            return FinishFilterQuantifier(k, filter.ToString());
          }
          else if (parseState == ParseState.FilterDeciding)
          {
            switch (filter)
            {
              case 't':
                if (k == 'o' || k == 'n')
                {
                  AddFilter(filter.ToString(), k.ToString(), false);
                  validity = EntireCommandStatus.Valid;
                  return validity;
                }
                else if (k == ' ')
                {
                  AddFilter(filter.ToString(), k.ToString(), true);
                  validity = EntireCommandStatus.Valid;
                  return validity;
                }
                else
                {
                  activeFilter = null;
                  return NotValid();
                }
              case 'l':
                if (k == 'e' || k == 't' || k == 'c')
                {
                  AddFilter(filter.ToString(), k.ToString(), false);
                  validity = EntireCommandStatus.Valid;
                  return validity;
                }
                else
                {
                  activeFilter = null;
                  return NotValid();
                }
              case 'o':
                if (k == 'a' || k == 's')
                {
                  AddFilter(filter.ToString(), k.ToString(), false);
                  validity = EntireCommandStatus.Valid;
                  return validity;
                }
                else
                {
                  activeFilter = null;
                  return NotValid();
                }
              case 'm':
                if (k == 'f' || k == 't')
                {
                  AddFilter(filter.ToString(), k.ToString(), false);
                  validity = EntireCommandStatus.Valid;
                  return validity;
                }
                else
                {
                  activeFilter = null;
                  return NotValid();
                }
            }
          }
          else
          {
            activeFilter = null;
            validity = EntireCommandStatus.Invalid;
            return validity;
          }
        }
        activeFilter = null;
        return NotValid();
      }

      //choice mode
      else if (state == State.Choice)
      {

        if (normalChoosingMode)
        {
          if (parseState != ParseState.Start && parseState != ParseState.ReadingQuantifier)
          {
            if (k == 'g')
            {
              command = new Command { Mode = state, Direction = Direct.Up, Quantity = 0 };
              validity = EntireCommandStatus.Valid;
              return validity;
            }
            return NotValid();
          }

          switch (k)
          {
            case '\n':
              // Defensive guard: never manufacture a selection
              // when the current search has no result rows.
              if (HasCurrentSearchResults)
                FoundTheSearchedVerse();

              validity = EntireCommandStatus.Valid;
              return validity;

            case InputKeyTokens.Escape:
              validity = EntireCommandStatus.Incomplete;
              return validity;

            case InputKeyTokens.CtrlD:
              command = new Command { Mode = state, Direction = Direct.Down, Quantity = 20 };
              validity = EntireCommandStatus.Valid;
              return validity;

            case InputKeyTokens.CtrlU:
              command = new Command { Mode = state, Direction = Direct.Up, Quantity = 20 };
              validity = EntireCommandStatus.Valid;
              return validity;

            case InputKeyTokens.CtrlF:
              command = new Command { Mode = state, Direction = Direct.Down, Quantity = 40 };
              validity = EntireCommandStatus.Valid;
              return validity;

            case InputKeyTokens.CtrlB:
              command = new Command { Mode = state, Direction = Direct.Up, Quantity = 40 };
              validity = EntireCommandStatus.Valid;
              return validity;

            case 'g':
              parseState = ParseState.FilterBookAlias;
              commandString += k;
              validity = EntireCommandStatus.Incomplete;
              return validity;

            case 'G':
              command = new Command { Mode = state, Direction = Direct.Down, Quantity = 0 };
              validity = EntireCommandStatus.Valid;
              return validity;

            case 'i':
              normalChoosingMode = false;
              commandString = "*" + choiceCommandBuffer;
              validity = EntireCommandStatus.Valid;
              return validity;

            case 'c':
              normalChoosingMode = false;
              choiceCommandBuffer = "";
              commandString = "*";
              validity = EntireCommandStatus.Valid;
              return validity;

            default:
              return FeedMovement(k);
          }
        }
        else
        {

          //filtering out choices mode
          switch (k)
          {
            case InputKeyTokens.Escape:
              normalChoosingMode = true;
              validity = EntireCommandStatus.Valid;
              return validity;
            case InputKeyTokens.CtrlD:
            case InputKeyTokens.CtrlU:
              break;
            case '\b':
              if (choiceCommandBuffer.Length == 0)
              {
                // Do not submit an unnecessary empty command.
                commandString = "*";
                validity = EntireCommandStatus.Incomplete;
                return validity;
              }

              choiceCommandBuffer = choiceCommandBuffer[..^1];
              break;

            case InputKeyTokens.CtrlBackspace:
              if (choiceCommandBuffer.Length == 0)
              {
                // Ctrl+Backspace on an empty absolute path is
                // a no-op, not an empty search submission.
                commandString = "*";
                validity = EntireCommandStatus.Incomplete;
                return validity;
              }

              choiceCommandBuffer = DeletePreviousWord(choiceCommandBuffer);
              break;

            default:
              // Never leak an encoded modifier token into the absolute path.
              if (!IsPrivateUseInputToken(k))
                choiceCommandBuffer += k;
              break;
          }
          return ShipOutChoiceCommand(choiceCommandBuffer);
        }
      }
      else
      {
        activeFilter = null;
        return NotValid();
      }
    }

    private EntireCommandStatus FinishFilterQuantifier(char k, string whichFilter)
    {
      {
        if (quantifier == 0 && k == ' ')
        {
          AddFilter(whichFilter, " ", true);
          validity = EntireCommandStatus.Valid;
          return validity;
        }
        //user (may have) typed an alias to a number
        if (_actionCatalog.TryGetRegularQuantifierValue(k, out int digit))
        {
          quantifier = (quantifier) * 10 + digit;
          validity = EntireCommandStatus.Incomplete;
          return validity;
        }

        //user typed an actual number
        if (char.IsDigit(k))
        {
          quantifier = (quantifier) * 10 + (int)char.GetNumericValue(k);
          validity = EntireCommandStatus.Incomplete;
          return validity;
        }

        // A bare j/k means one step, just like ordinary navigation commands.
        // Without this default, cj/ck/vj/vk were encoded as 0j/0k and did not move.
        if (quantifier == 0 && (k == 'j' || k == 'k'))
          quantifier = 1;

        if (k == 'j' || k == 'k' || k == ' ')
        {
          string quantifierString = quantifier.ToString();
          string optionString = quantifierString + k.ToString();

          AddFilter(whichFilter, optionString, false);
          validity = EntireCommandStatus.Valid;
          return validity;
        }
        else
        {
          activeFilter = null;
          return NotValid();
        }
      }
    }

    public string CurrentCommandInfo()
    {
      string result = commandString;
      if (validity == EntireCommandStatus.Incomplete)
      {
        return result;
      }

      commandString = "";
      if (justANormalStateChange && state != State.Query && state != State.Choice)
      {
        // Match the WPF parser: leave this flag for CommandColor / the
        // Guided visual-state calculation to consume after the text update.
        return "";
      }
      return result;
    }

    private void AddFilter(string whichFilter, string option, bool weAreDeleting)
    {
      string[] filterParts = wholeQueryWithCommas.Split(',');
      string newFilter = whichFilter + option;
      int filterIndex;
      switch (whichFilter)
      {
        case "b":
          filterIndex = 1;
          break;
        case "c":
          filterIndex = 2;
          break;
        case "v":
          filterIndex = 3;
          break;
        case "t":
          filterIndex = 4;
          break;
        case "l":
          filterIndex = 5;
          break;
        case "o":
          filterIndex = 6;
          break;
        case "m":
          filterIndex = 7;
          break;
        default:
          filterIndex = 0;
          break;
      }
      if (weAreDeleting)
      {
        filterParts[filterIndex] = "";
      }
      else
      {
        filterParts[filterIndex] = newFilter;
      }
      activeFilter = null;
      parseState = ParseState.Start;
      commandBuffer = string.Empty;
      quantifier = 0;
      wholeQueryWithCommas = string.Join(',', filterParts);
      NotifySearchDraftVisibilityChanged();
      AFilterWasChanged();
    }

    private EntireCommandStatus HistoryCommands(Direct direction)
    {
      command = new Command { Mode = state, Quantity = 0, Direction = direction };
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private EntireCommandStatus FeedMovement(char k)
    {
      // Search Choice still uses its original character-oriented movement
      // parser in Stage 2. Its key aliases now come from ActionCatalog, but
      // its input ownership and command grammar are unchanged.
      if (state == State.Choice)
        return FeedSearchChoiceMovement(k);

      // Actual digits remain ordinary text input. Alias and fast quantities
      // are action-driven and are deliberately absent from this character path.
      if (char.IsDigit(k))
      {
        quantifier = (quantifier) * 10 + (int)char.GetNumericValue(k);
        if (quantifier > 1000)
        {
          return NotValid();
        }
        previousQuantifier = quantifier;
        parseState = ParseState.ReadingQuantifier;
        validity = EntireCommandStatus.Incomplete;
        return validity;
      }

      return NotValid();
    }

    private EntireCommandStatus FeedSearchChoiceMovement(char k)
    {
      if (k == '.' && parseState != ParseState.ReadingQuantifier)
      {
        quantifier = previousQuantifier;
        return CompleteMovement(Direct.Absolute);
      }

      if (parseState == ParseState.Start &&
          _actionCatalog.TryGetFastQuantifierValue(k, out int fastQuantity))
      {
        quantifier = fastQuantity;
        previousQuantifier = fastQuantity;
        return CompleteMovement(Direct.Absolute);
      }

      if (_actionCatalog.TryGetRegularQuantifierValue(k, out int digit))
      {
        quantifier = (quantifier * 10) + digit;
        if (quantifier > 1000)
          return NotValid();

        previousQuantifier = quantifier;
        parseState = ParseState.ReadingQuantifier;
        validity = EntireCommandStatus.Incomplete;
        return validity;
      }

      if (char.IsDigit(k))
      {
        quantifier = (quantifier * 10) + (int)char.GetNumericValue(k);
        if (quantifier > 1000)
          return NotValid();

        previousQuantifier = quantifier;
        parseState = ParseState.ReadingQuantifier;
        validity = EntireCommandStatus.Incomplete;
        return validity;
      }

      if (quantifier == 0)
        quantifier = 1;

      if (k == 'j')
        return CompleteMovement(Direct.Down);
      if (k == 'k')
        return CompleteMovement(Direct.Up);

      return NotValid();
    }

    private EntireCommandStatus CompleteMovement(Direct direction)
    {
      if (quantifier != 0 && quantifier <= 200)
      {
        command = new Command
        {
          Mode = state,
          Quantity = quantifier,
          Direction = direction
        };

        validity = EntireCommandStatus.Valid;
        return validity;
      }

      return NotValid();
    }

    private EntireCommandStatus TranslationChange()
    {
      command = new Command
      {
        Mode = state,
        Quantity = 200,
        Direction = Direct.Absolute
      };
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private EntireCommandStatus ToggleUI()
    {
      command = new Command { Mode = state, Quantity = 300, Direction = Direct.Absolute };
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private EntireCommandStatus HelpWasRequested()
    {
      command = new Command { Mode = state, Quantity = 400, Direction = Direct.Absolute };
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private EntireCommandStatus CopyTheVerse()
    {
      command = new Command { Mode = state, Quantity = 500, Direction = Direct.Absolute };
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private EntireCommandStatus CopyTheTitle()
    {
      command = new Command { Mode = state, Quantity = 600, Direction = Direct.Absolute };
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private EntireCommandStatus CopyAll()
    {
      command = new Command { Mode = state, Quantity = 900, Direction = Direct.Absolute };
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private EntireCommandStatus InterfaceChange()
    {
      command = new Command { Mode = state, Quantity = 1000, Direction = Direct.Absolute };
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private void AFilterWasChanged()
    {
      // Quantity 1 refreshes the filter model, not the search results.
      command = new Command { Mode = State.Query, Direction = Direct.Absolute, Quantity = 1, SearchText = wholeQueryWithCommas };
    }

    private EntireCommandStatus ShipOutProperSearchCommand()
    {
      // Capture the source phrase before the structured search draft is
      // handed to the database. MainWindow must never parse SearchText
      // to reconstruct the user's original input.
      command = new Command { Mode = State.Query, Quantity = 0, Direction = Direct.Absolute, SearchText = wholeQueryWithCommas };
      if (isAllowed)
      {
        AdminSession?.Invoke();
        validity = EntireCommandStatus.Valid;
        return validity;
      }

      lastSubmittedSearch = wholeQueryWithCommas;
      parseState = ParseState.Start;
      commandBuffer = string.Empty;
      quantifier = 0;
      activeFilter = null;
      NotifySearchDraftVisibilityChanged();
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private void SyncQueryIntoSearchDraft()
    {
      string[] filterParts = wholeQueryWithCommas.Split(',');
      if (filterParts.Length != 8)
      {
        throw new InvalidOperationException(
            "The search draft must contain exactly eight fields.");
      }

      filterParts[0] = searchQuery;
      wholeQueryWithCommas = string.Join(',', filterParts);
      NotifySearchDraftVisibilityChanged();
    }

    private void NotifySearchDraftVisibilityChanged()
    {
      bool canSubmitFromCurrentState =
        (state == State.Query || state == State.Filter) &&
        parseState == ParseState.Start &&
        activeFilter == null;

      bool hasUnsubmittedChanges = !string.Equals(
          wholeQueryWithCommas,
          lastSubmittedSearch,
          StringComparison.Ordinal);

      bool enterVisible = canSubmitFromCurrentState && hasUnsubmittedChanges;
      PressEnterVisibilityChanged?.Invoke(enterVisible);
    }

    // Leaves Query / Filter / Choice mode through the same cleanup path
    // used by pressing '/'. MainWindow uses this when it consumes a special
    // submitted search so the parser, rather than WPF, restores its prior mode.
    public void ExitSearchMode()
    {
      if (state != State.Query && state != State.Filter && state != State.Choice)
        return;

      isAllowed = false;
      justANormalStateChange = true;
      state = previousStateBeforeSearch;
      ResetCommand();
      choiceCommandBuffer = string.Empty;
      normalChoosingMode = true;
      activeFilter = null;
      commandString = string.Empty;
      searchResultsAvailable = false;
      NotifySearchDraftVisibilityChanged();
      SearchUiVisibilityChanged?.Invoke(false);
      validity = EntireCommandStatus.Valid;
    }

    private void BeginSearchMode()
    {
      previousStateBeforeSearch = state;
      state = State.Query;
      justANormalStateChange = true;

      // Results belong to the previous mode/session and must not be
      // navigable until this session submits a search of its own.
      searchResultsAvailable = false;
      choiceCommandBuffer = string.Empty;
      normalChoosingMode = true;

      EnterQueryState();
      SearchUiVisibilityChanged?.Invoke(true);
    }

    private void EnterQueryState()
    {
      // Query mode starts with no unfinished filter token. This method
      // is also used when tabbing back to Query, so it must not reopen
      // or reset the current search session's result availability.
      parseState = ParseState.Start;
      commandBuffer = string.Empty;
      quantifier = 0;
      activeFilter = null;
      commandString = "/" + searchQuery;
      SyncQueryIntoSearchDraft();
    }

    public void SetSearchResultsAvailable(bool available)
    {
      searchResultsAvailable = available;
    }

    // A result list is selectable only while it still corresponds to the
    // exact draft that produced it. Editing and then reverting a draft
    // makes the previous result set current again without a new search.
    private bool HasCurrentSearchResults =>
      searchResultsAvailable &&
      string.Equals(
          wholeQueryWithCommas,
          lastSubmittedSearch,
          StringComparison.Ordinal);

    public bool SearchResultsAvailable => HasCurrentSearchResults;

    private bool HasSearchCriteria()
    {
      string[] parts = wholeQueryWithCommas.Split(',');

      // Phrase plus book/chapter/verse/testament are the fields that
      // actually identify content. Language/order/case alone do not.
      return parts.Take(5).Any(part => !string.IsNullOrWhiteSpace(part));
    }

    private void FoundTheSearchedVerse()
    {
      command = new Command { Mode = State.Choice, Direction = Direct.Absolute, Quantity = 0 };
    }

    private EntireCommandStatus ShipOutChoiceCommand(string searchText)
    {
      commandString = "*" + searchText;
      command = new Command { Mode = state, Direction = Direct.Absolute, Quantity = 1, SearchText = searchText };
      validity = EntireCommandStatus.Valid;
      return validity;
    }


    private EntireCommandStatus NotValid()
    {
      validity = EntireCommandStatus.Invalid;
      ResetCommand();
      activeFilter = null;
      NotifySearchDraftVisibilityChanged();
      return validity;
    }

    public Command? TakeCommand()
    {
      Command? result = command;
      ResetCommand();
      return result;
    }

    public void SelectNavigationMode(State target)
    {
      if (target != State.B && target != State.C &&
          target != State.V && target != State.S)
      {
        throw new ArgumentOutOfRangeException(nameof(target));
      }

      // Re-selecting semicolon mode is a no-op so clicking its label
      // cannot reset an unfinished semicolon command. Preserve the
      // original B/C/V mode-click behavior.
      if (state == State.S && target == State.S)
        return;

      bool leavingSearch =
        state == State.Query ||
        state == State.Filter ||
        state == State.Choice;

      bool leavingMarkSelection =
        parseState == ParseState.TeleportingToMark;

      if (leavingMarkSelection)
      {
        ShowMarks?.Invoke(false);
      }

      state = target;
      previousStateBeforeSearch = target;

      // Cancel unfinished input.
      ResetCommand();
      choiceCommandBuffer = string.Empty;
      activeFilter = null;
      commandString = string.Empty;

      if (leavingSearch)
      {
        NotifySearchDraftVisibilityChanged();
        SearchUiVisibilityChanged?.Invoke(false);
      }

      validity = EntireCommandStatus.Valid;
      justANormalStateChange = true;
    }

    /// <summary>
    /// Edits the active search draft from a bottom-list filter chip. Location
    /// filters are removed; the always-present language/order/case chips cycle
    /// through their supported values. The resulting normal parser command is
    /// consumed by MainViewModel and sent through Navigator like keyboard input.
    /// </summary>
    public bool RemoveSearchFilter(string filterLabel)
    {
      if (state != State.Query && state != State.Filter && state != State.Choice)
        return false;

      string key = filterLabel.Trim();
      int fieldIndex = key.StartsWith("Book:", StringComparison.OrdinalIgnoreCase) ? 1 :
        key.StartsWith("Chapter:", StringComparison.OrdinalIgnoreCase) ? 2 :
        key.StartsWith("Verse:", StringComparison.OrdinalIgnoreCase) ? 3 :
        key.StartsWith("Testament:", StringComparison.OrdinalIgnoreCase) ? 4 :
        key.StartsWith("Language:", StringComparison.OrdinalIgnoreCase) ? 5 :
        key.StartsWith("Order:", StringComparison.OrdinalIgnoreCase) ? 6 :
        key.StartsWith("Match-case:", StringComparison.OrdinalIgnoreCase) ? 7 : -1;

      if (fieldIndex < 1)
        return false;

      string[] parts = wholeQueryWithCommas.Split(',');
      if (parts.Length != 8)
        return false;

      switch (fieldIndex)
      {
        case 5: // Tagalog -> English -> current translation -> Tagalog
          parts[fieldIndex] = parts[fieldIndex] switch
          {
            "lt" => "le",
            "le" => "lc",
            _ => "lt"
          };
          break;
        case 6: // Strict <-> Any
          parts[fieldIndex] = string.Equals(parts[fieldIndex], "oa", StringComparison.OrdinalIgnoreCase)
            ? "os"
            : "oa";
          break;
        case 7: // Match-case False <-> True
          parts[fieldIndex] = string.Equals(parts[fieldIndex], "mt", StringComparison.OrdinalIgnoreCase)
            ? "mf"
            : "mt";
          break;
        default:
          if (string.IsNullOrEmpty(parts[fieldIndex]))
            return false;
          parts[fieldIndex] = string.Empty;
          break;
      }

      wholeQueryWithCommas = string.Join(',', parts);
      searchQuery = parts[0];
      state = State.Filter;
      parseState = ParseState.Start;
      commandBuffer = string.Empty;
      quantifier = 0;
      activeFilter = null;
      commandString = string.Empty;
      validity = EntireCommandStatus.Valid;
      NotifySearchDraftVisibilityChanged();
      AFilterWasChanged();
      return true;
    }

    public string CurrentSearchDraft => wholeQueryWithCommas;

    /// <summary>Whether the current search draft is complete enough to run without Enter.</summary>
    public bool CanRunSearchImmediately =>
      (state == State.Query || state == State.Filter || state == State.Choice) &&
      HasSearchCriteria() && parseState == ParseState.Start && activeFilter == null;

    /// <summary>Marks the current draft as the source of the live result set.</summary>
    public void MarkInstantSearchCompleted()
    {
      lastSubmittedSearch = wholeQueryWithCommas;
      NotifySearchDraftVisibilityChanged();
    }

    private static bool IsPrivateUseInputToken(char value) =>
      value >= '\uE000' && value <= '\uE2FF';

    public CommandVisualState GetCommandVisualState(bool classic)
    {
      switch (validity)
      {
        case EntireCommandStatus.Incomplete:
          return CommandVisualState.Incomplete;

        case EntireCommandStatus.Invalid:
          return CommandVisualState.Invalid;

        case EntireCommandStatus.Valid:
          bool wasNormalChange = justANormalStateChange;
          justANormalStateChange = false;
          return wasNormalChange && !classic
            ? CommandVisualState.ValidSubtle
            : CommandVisualState.Valid;

        default:
          return CommandVisualState.Default;
      }
    }


    // Removes the previous whitespace-delimited word, along with the
    // single separator immediately before it. This mirrors the existing
    // query-mode behaviour while also handling tabs and other whitespace.
    private static string DeletePreviousWord(string value)
    {
      if (string.IsNullOrEmpty(value))
        return string.Empty;

      int end = value.Length;

      // Ignore whitespace immediately before the caret.
      while (end > 0 && char.IsWhiteSpace(value[end - 1]))
        end--;

      if (end == 0)
        return string.Empty;

      // Find the beginning of the previous word.
      int start = end;
      while (start > 0 && !char.IsWhiteSpace(value[start - 1]))
        start--;

      // Also remove its preceding separator, matching the old query
      // implementation (e.g. "one two" becomes "one").
      if (start > 0)
        start--;

      return value[..start];
    }
  }
}
