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
    // Search fields 1..7 are stored independently from the query (field 0).
    // The serialized command is materialized lazily only when a search is
    // submitted or the instant-search runner actually needs its snapshot.
    private readonly string[] searchFilterFields = ["", "", "", "", "lt", "os", "mf"];
    private readonly string[] submittedSearchFilterFields = ["", "", "", "", "lt", "os", "mf"];
    private string submittedSearchQuery = string.Empty;
    private string? cachedSearchDraft;
    private bool? lastReportedEnterVisibility;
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
      cachedSearchDraft = null;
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

      // Physical Search gestures are resolved before this method by the
      // semantic keyboard map. Feed(char) remains the ordinary-text path for
      // query text, filter aliases/values, and absolute-path characters.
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
          if (state == State.Choice && normalChoosingMode && parseState == ParseState.Start)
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

        // Search state and Query editing actions. These actions are resolved
        // from the active Search parser context; ordinary query characters
        // still enter through Feed(char).
        case ActionIds.SearchExit:
          if (!IsSearchState())
            return NotValid();
          ExitSearchMode();
          return validity;

        case ActionIds.SearchNextState:
          return CycleSearchState(forward: true);
        case ActionIds.SearchPreviousState:
          return CycleSearchState(forward: false);
        case ActionIds.SearchSubmit:
          return SubmitSearch();
        case ActionIds.SearchQueryBackspace:
          return EditSearchQuery(previousWord: false);
        case ActionIds.SearchQueryDeletePreviousWord:
          return EditSearchQuery(previousWord: true);

        // Filter selectors are actions only at FilterStart. Book aliases and
        // numeric/filter values remain ordinary input in their own contexts.
        case ActionIds.SearchFilterSelectBook:
          return SelectSearchFilter('b');
        case ActionIds.SearchFilterSelectChapter:
          return SelectSearchFilter('c');
        case ActionIds.SearchFilterSelectVerse:
          return SelectSearchFilter('v');
        case ActionIds.SearchFilterSelectTestament:
          return SelectSearchFilter('t');
        case ActionIds.SearchFilterSelectLanguage:
          return SelectSearchFilter('l');
        case ActionIds.SearchFilterSelectOrder:
          return SelectSearchFilter('o');
        case ActionIds.SearchFilterSelectMatchCase:
          return SelectSearchFilter('m');

        case ActionIds.SearchFilterRemoveBook:
          if (state != State.Filter || parseState != ParseState.FilterBookAlias || activeFilter != 'b')
            return NotValid();
          AddFilter("b", " ", true);
          validity = EntireCommandStatus.Valid;
          return validity;
        case ActionIds.SearchFilterFinishQuantifier:
          return FinishActiveFilterQuantifier(' ');
        case ActionIds.SearchFilterFinishQuantifierDown:
          return FinishActiveFilterQuantifier('j');
        case ActionIds.SearchFilterFinishQuantifierUp:
          return FinishActiveFilterQuantifier('k');

        case ActionIds.SearchFilterTestamentOld:
          return ApplySearchFilterDecision('t', 'o');
        case ActionIds.SearchFilterTestamentNew:
          return ApplySearchFilterDecision('t', 'n');
        case ActionIds.SearchFilterTestamentRemove:
          return ApplySearchFilterDecision('t', ' ', remove: true);
        case ActionIds.SearchFilterLanguageEnglish:
          return ApplySearchFilterDecision('l', 'e');
        case ActionIds.SearchFilterLanguageTagalog:
          return ApplySearchFilterDecision('l', 't');
        case ActionIds.SearchFilterLanguageCurrent:
          return ApplySearchFilterDecision('l', 'c');
        case ActionIds.SearchFilterOrderAny:
          return ApplySearchFilterDecision('o', 'a');
        case ActionIds.SearchFilterOrderStrict:
          return ApplySearchFilterDecision('o', 's');
        case ActionIds.SearchFilterMatchCaseFalse:
          return ApplySearchFilterDecision('m', 'f');
        case ActionIds.SearchFilterMatchCaseTrue:
          return ApplySearchFilterDecision('m', 't');

        // Choice mode actions. The two 'g' presses deliberately resolve in
        // different contexts: the first establishes FilterBookAlias, and the
        // second is resolved only while SearchChoicePrefixPending is active.
        case ActionIds.SearchChoiceSelectResult:
          if (state != State.Choice || !normalChoosingMode ||
              parseState is not (ParseState.Start or ParseState.ReadingQuantifier))
            return NotValid();
          if (HasCurrentSearchResults)
            FoundTheSearchedVerse();
          validity = EntireCommandStatus.Valid;
          return validity;
        case ActionIds.SearchChoiceEscapeNoOp:
          if (state != State.Choice || !normalChoosingMode ||
              parseState is not (ParseState.Start or ParseState.ReadingQuantifier))
            return NotValid();
          validity = EntireCommandStatus.Incomplete;
          return validity;
        case ActionIds.SearchChoiceMoveDown20:
          return MoveSearchChoiceBy(Direct.Down, 20);
        case ActionIds.SearchChoiceMoveUp20:
          return MoveSearchChoiceBy(Direct.Up, 20);
        case ActionIds.SearchChoiceMoveDown40:
          return MoveSearchChoiceBy(Direct.Down, 40);
        case ActionIds.SearchChoiceMoveUp40:
          return MoveSearchChoiceBy(Direct.Up, 40);
        case ActionIds.SearchChoiceGoTopPrefix:
          if (state != State.Choice || !normalChoosingMode ||
              parseState is not (ParseState.Start or ParseState.ReadingQuantifier))
            return NotValid();
          parseState = ParseState.FilterBookAlias;
          // The original parser displays the first g twice while it waits for
          // the second one. Preserve that pending-command presentation.
          if (displayToken != '\0')
            AddCharToCommandInfo(displayToken);
          else if (!string.IsNullOrEmpty(displayFallback))
            commandString += displayFallback;
          validity = EntireCommandStatus.Incomplete;
          return validity;
        case ActionIds.MoveAbsoluteTop:
          if (state != State.Choice || !normalChoosingMode || parseState != ParseState.FilterBookAlias)
            return NotValid();
          command = new Command { Mode = state, Direction = Direct.Up, Quantity = 0 };
          validity = EntireCommandStatus.Valid;
          return validity;
        case ActionIds.MoveAbsoluteBottom:
          if (state != State.Choice || !normalChoosingMode ||
              parseState is not (ParseState.Start or ParseState.ReadingQuantifier))
            return NotValid();
          command = new Command { Mode = state, Direction = Direct.Down, Quantity = 0 };
          validity = EntireCommandStatus.Valid;
          return validity;
        case ActionIds.SearchChoiceAbsolutePathRetain:
          if (state != State.Choice || !normalChoosingMode ||
              parseState is not (ParseState.Start or ParseState.ReadingQuantifier))
            return NotValid();
          normalChoosingMode = false;
          commandString = "*" + choiceCommandBuffer;
          validity = EntireCommandStatus.Valid;
          return validity;
        case ActionIds.SearchChoiceAbsolutePathClear:
          if (state != State.Choice || !normalChoosingMode ||
              parseState is not (ParseState.Start or ParseState.ReadingQuantifier))
            return NotValid();
          normalChoosingMode = false;
          choiceCommandBuffer = string.Empty;
          commandString = "*";
          validity = EntireCommandStatus.Valid;
          return validity;
        case ActionIds.SearchChoiceAbsolutePathExit:
          if (state != State.Choice || normalChoosingMode)
            return NotValid();
          normalChoosingMode = true;
          validity = EntireCommandStatus.Valid;
          return validity;
        case ActionIds.SearchChoiceAbsolutePathBackspace:
          return EditAbsolutePath(previousWord: false);
        case ActionIds.SearchChoiceAbsolutePathDeletePreviousWord:
          return EditAbsolutePath(previousWord: true);

        default:
          return NotValid();
      }
    }

    private bool IsSearchState() =>
      state is State.Query or State.Filter or State.Choice;

    private EntireCommandStatus CycleSearchState(bool forward)
    {
      if (!IsSearchState())
        return NotValid();

      // Match Search(char)'s special empty-query and unfinished-filter rules.
      if (state == State.Query && !HasSearchCriteria())
      {
        commandString = "/" + searchQuery;
        validity = EntireCommandStatus.Valid;
        NotifySearchDraftVisibilityChanged();
        return validity;
      }

      if (state == State.Filter &&
          (parseState != ParseState.Start || activeFilter != null))
      {
        parseState = ParseState.Start;
        commandBuffer = string.Empty;
        quantifier = 0;
        activeFilter = null;
        commandString = string.Empty;
        NotifySearchDraftVisibilityChanged();
      }

      justANormalStateChange = true;
      commandString = string.Empty;
      state = forward
        ? state switch
        {
          State.Query => State.Filter,
          State.Filter => HasCurrentSearchResults ? State.Choice : State.Query,
          State.Choice => State.Query,
          _ => State.Query
        }
        : state switch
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

    private EntireCommandStatus SubmitSearch()
    {
      if (state == State.Query)
      {
        // Query text is already synchronized with the draft. Enter submits
        // only when a real search criterion exists, including the exact
        // `sudo -i` special-query path handled by ShipOutProperSearchCommand.
        if (!HasSearchCriteria())
        {
          commandString = string.Empty;
          validity = EntireCommandStatus.Valid;
          NotifySearchDraftVisibilityChanged();
          return validity;
        }

        isAllowed = string.Equals(searchQuery, "sudo -i", StringComparison.Ordinal);
        state = State.Filter;
        commandString = string.Empty;
        return ShipOutProperSearchCommand();
      }

      if (state == State.Filter)
      {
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

      return NotValid();
    }

    private EntireCommandStatus EditSearchQuery(bool previousWord)
    {
      if (state != State.Query)
        return NotValid();

      if (previousWord)
      {
        searchQuery = DeletePreviousWord(searchQuery);
      }
      else if (searchQuery.Length > 0)
      {
        searchQuery = searchQuery[..^1];
      }

      SyncQueryIntoSearchDraft();
      commandString = "/" + searchQuery;
      validity = EntireCommandStatus.Incomplete;
      return validity;
    }

    private EntireCommandStatus SelectSearchFilter(char filter)
    {
      if (state != State.Filter || parseState != ParseState.Start || activeFilter != null)
        return NotValid();

      switch (filter)
      {
        case 'b':
          parseState = ParseState.FilterBookAlias;
          break;
        case 'c':
        case 'v':
          parseState = ParseState.FilterQuantifier;
          break;
        case 't':
        case 'l':
        case 'o':
        case 'm':
          parseState = ParseState.FilterDeciding;
          break;
        default:
          return NotValid();
      }

      activeFilter = filter;
      validity = EntireCommandStatus.Incomplete;
      NotifySearchDraftVisibilityChanged();
      return validity;
    }

    private EntireCommandStatus ApplySearchFilterDecision(
        char expectedFilter,
        char option,
        bool remove = false)
    {
      if (state != State.Filter || parseState != ParseState.FilterDeciding ||
          activeFilter != expectedFilter)
        return NotValid();

      AddFilter(expectedFilter.ToString(), option.ToString(), remove);
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private EntireCommandStatus FinishActiveFilterQuantifier(char terminator)
    {
      if (state != State.Filter || parseState != ParseState.FilterQuantifier ||
          activeFilter is not char filter)
        return NotValid();

      return FinishFilterQuantifier(terminator, filter.ToString());
    }

    private EntireCommandStatus MoveSearchChoiceBy(Direct direction, int quantity)
    {
      if (state != State.Choice || !normalChoosingMode ||
          parseState is not (ParseState.Start or ParseState.ReadingQuantifier))
        return NotValid();

      command = new Command { Mode = state, Direction = direction, Quantity = quantity };
      validity = EntireCommandStatus.Valid;
      return validity;
    }

    private EntireCommandStatus EditAbsolutePath(bool previousWord)
    {
      if (state != State.Choice || normalChoosingMode)
        return NotValid();

      if (choiceCommandBuffer.Length == 0)
      {
        commandString = "*";
        validity = EntireCommandStatus.Incomplete;
        return validity;
      }

      choiceCommandBuffer = previousWord
        ? DeletePreviousWord(choiceCommandBuffer)
        : choiceCommandBuffer[..^1];
      return ShipOutChoiceCommand(choiceCommandBuffer);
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
      bool searchChoiceMovement =
        state == State.Choice && normalChoosingMode &&
        parseState is ParseState.Start or ParseState.ReadingQuantifier;

      if (!bookMovement && !chapterOrVerseMovement && !searchChoiceMovement)
        return NotValid();

      if (bookMovement)
        commandBuffer = string.Empty;

      if (quantifier == 0)
        quantifier = 1;

      return CompleteMovement(direction);
    }

    private EntireCommandStatus FeedQuantifierAction(int digitOrQuantity, bool fast)
    {
      if (state == State.Filter && parseState == ParseState.FilterQuantifier && !fast)
      {
        quantifier = (quantifier * 10) + digitOrQuantity;
        validity = EntireCommandStatus.Incomplete;
        return validity;
      }

      if (state == State.Choice && normalChoosingMode)
      {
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
      // Physical Search controls are handled by FeedAction after context-aware
      // gesture resolution. This method receives ordinary text only.
      if (state == State.Query)
      {
        if (char.IsControl(k) || IsPrivateUseInputToken(k))
        {
          validity = EntireCommandStatus.Invalid;
          return validity;
        }

        searchQuery += k;
        SyncQueryIntoSearchDraft();
        commandString = "/" + searchQuery;
        validity = EntireCommandStatus.Incomplete;
        return validity;
      }

      if (state == State.Filter)
      {
        if (activeFilter is null)
          return NotValid();

        if (parseState == ParseState.FilterBookAlias)
        {
          // Book aliases are user text, not keybinds. The selector and
          // space-to-remove gesture are resolved separately in their own
          // SearchFilterStart / SearchFilterBook contexts.
          if (char.IsControl(k) || IsPrivateUseInputToken(k))
            return NotValid();

          commandBuffer += k;
          if (BCommands.TryGetValue(commandBuffer, out int position))
          {
            AddFilter("b", position.ToString(), false);
            commandBuffer = string.Empty;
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

        if (parseState == ParseState.FilterQuantifier)
        {
          // Quantity digits and aliases are semantic quantifier actions.
          // Any remaining character is not a filter value.
          return NotValid();
        }

        if (parseState == ParseState.FilterDeciding)
        {
          // Testament/language/order/match-case options are semantic actions
          // resolved only in the matching decision context.
          activeFilter = null;
          return NotValid();
        }

        activeFilter = null;
        return NotValid();
      }

      if (state == State.Choice)
      {
        if (!normalChoosingMode)
        {
          // Only ordinary printable text can extend an absolute path. Escape,
          // Backspace and Ctrl+Backspace are handled by their semantic actions;
          // control/private-use tokens must never become path characters.
          if (char.IsControl(k) || IsPrivateUseInputToken(k))
          {
            validity = EntireCommandStatus.Invalid;
            return validity;
          }

          choiceCommandBuffer += k;
          return ShipOutChoiceCommand(choiceCommandBuffer);
        }

        // Choice movement, selection, prefixes, quantifiers and submode
        // switches are all semantic actions. Unbound text is not a command.
        return NotValid();
      }

      activeFilter = null;
      return NotValid();
    }

    private EntireCommandStatus FinishFilterQuantifier(char k, string whichFilter)
    {
      if (quantifier == 0 && k == ' ')
      {
        AddFilter(whichFilter, " ", true);
        validity = EntireCommandStatus.Valid;
        return validity;
      }

      // A bare j/k means one step, just like ordinary navigation commands.
      // Without this default, cj/ck/vj/vk would be encoded as 0j/0k.
      if (quantifier == 0 && (k == 'j' || k == 'k'))
        quantifier = 1;

      if (k == 'j' || k == 'k' || k == ' ')
      {
        string optionString = quantifier.ToString() + k;
        AddFilter(whichFilter, optionString, false);
        validity = EntireCommandStatus.Valid;
        return validity;
      }

      activeFilter = null;
      return NotValid();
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
      if (filterIndex == 0)
        return;

      searchFilterFields[filterIndex - 1] = weAreDeleting ? string.Empty : newFilter;
      InvalidateSearchDraftCache();
      activeFilter = null;
      parseState = ParseState.Start;
      commandBuffer = string.Empty;
      quantifier = 0;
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
      command = new Command { Mode = State.Query, Direction = Direct.Absolute, Quantity = 1, SearchText = CurrentSearchDraft };
    }

    private EntireCommandStatus ShipOutProperSearchCommand()
    {
      // Capture the source phrase before the structured search draft is
      // handed to the database. MainWindow must never parse SearchText
      // to reconstruct the user's original input.
      command = new Command { Mode = State.Query, Quantity = 0, Direction = Direct.Absolute, SearchText = CurrentSearchDraft };
      if (isAllowed)
      {
        AdminSession?.Invoke();
        validity = EntireCommandStatus.Valid;
        return validity;
      }

      MarkCurrentSearchSubmitted();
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
      // The query already lives in its own field; only invalidate the lazy
      // serialized form. No split, temporary array or joined string is needed
      // for each typed/deleted character.
      InvalidateSearchDraftCache();
      NotifySearchDraftVisibilityChanged();
    }

    private void InvalidateSearchDraftCache() => cachedSearchDraft = null;

    private string SerializeSearchDraft() => cachedSearchDraft ??= string.Concat(
      searchQuery, ",",
      searchFilterFields[0], ",",
      searchFilterFields[1], ",",
      searchFilterFields[2], ",",
      searchFilterFields[3], ",",
      searchFilterFields[4], ",",
      searchFilterFields[5], ",",
      searchFilterFields[6]);

    private bool HasUnsubmittedSearchChanges()
    {
      if (!string.Equals(searchQuery, submittedSearchQuery, StringComparison.Ordinal))
        return true;

      for (int i = 0; i < searchFilterFields.Length; i++)
      {
        if (!string.Equals(searchFilterFields[i], submittedSearchFilterFields[i], StringComparison.Ordinal))
          return true;
      }

      return false;
    }

    private void MarkCurrentSearchSubmitted()
    {
      submittedSearchQuery = searchQuery;
      Array.Copy(searchFilterFields, submittedSearchFilterFields, searchFilterFields.Length);
    }

    private void NotifySearchDraftVisibilityChanged()
    {
      bool canSubmitFromCurrentState =
        (state == State.Query || state == State.Filter) &&
        parseState == ParseState.Start &&
        activeFilter == null;

      bool hasUnsubmittedChanges = HasUnsubmittedSearchChanges();

      bool enterVisible = canSubmitFromCurrentState && hasUnsubmittedChanges;
      if (lastReportedEnterVisibility != enterVisible)
      {
        lastReportedEnterVisibility = enterVisible;
        PressEnterVisibilityChanged?.Invoke(enterVisible);
      }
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
      !HasUnsubmittedSearchChanges();

    public bool SearchResultsAvailable => HasCurrentSearchResults;

    private bool HasSearchCriteria()
    {
      // Phrase plus book/chapter/verse/testament are the fields that
      // actually identify content. Language/order/case alone do not.
      if (!string.IsNullOrWhiteSpace(searchQuery))
        return true;

      for (int i = 0; i < 4; i++)
      {
        if (!string.IsNullOrWhiteSpace(searchFilterFields[i]))
          return true;
      }

      return false;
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

      int filterIndex = fieldIndex - 1;

      switch (fieldIndex)
      {
        case 5: // Tagalog -> English -> current translation -> Tagalog
          searchFilterFields[filterIndex] = searchFilterFields[filterIndex] switch
          {
            "lt" => "le",
            "le" => "lc",
            _ => "lt"
          };
          break;
        case 6: // Strict <-> Any
          searchFilterFields[filterIndex] = string.Equals(searchFilterFields[filterIndex], "oa", StringComparison.OrdinalIgnoreCase)
            ? "os"
            : "oa";
          break;
        case 7: // Match-case False <-> True
          searchFilterFields[filterIndex] = string.Equals(searchFilterFields[filterIndex], "mt", StringComparison.OrdinalIgnoreCase)
            ? "mf"
            : "mt";
          break;
        default:
          if (string.IsNullOrEmpty(searchFilterFields[filterIndex]))
            return false;
          searchFilterFields[filterIndex] = string.Empty;
          break;
      }

      InvalidateSearchDraftCache();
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

    public string CurrentSearchDraft => SerializeSearchDraft();

    /// <summary>Whether the current search draft is complete enough to run without Enter.</summary>
    public bool CanRunSearchImmediately =>
      (state == State.Query || state == State.Filter || state == State.Choice) &&
      HasSearchCriteria() && parseState == ParseState.Start && activeFilter == null;

    /// <summary>Marks the current draft as the source of the live result set.</summary>
    public void MarkInstantSearchCompleted()
    {
      MarkCurrentSearchSubmitted();
      NotifySearchDraftVisibilityChanged();
    }

    private static bool IsPrivateUseInputToken(char value) =>
      value >= '\uE000' && value <= '\uF8FF';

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
