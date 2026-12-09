using System;
using navigationshurely.normalmodels;
using navigationshurely.data;
using Avalonia.Input;

namespace navigationshurely.normalinput
{
  // Shared token definitions keep InputHandler and Linguist in agreement.
  // Ctrl-key tokens retain the existing 0xE000 + Avalonia Key encoding.
  public static class InputKeyTokens
  {
    public const char ShiftTab = '\uE300';
    public const char Escape = '\uE301';
    public const char CtrlF = (char)(0xE000 + (int)Key.F);
    public const char CtrlB = (char)(0xE000 + (int)Key.B);
    public const char CtrlD = (char)(0xE000 + (int)Key.D);
    public const char CtrlU = (char)(0xE000 + (int)Key.U);
    public const char CtrlQ = (char)(0xE000 + (int)Key.Q);
    public const char CtrlBackspace = (char)(0xE000 + (int)Key.Back);

    public static char Control(Key key) => (char)(0xE000 + (int)key);
  }

  public class InputHandler
  {
    private Linguist _linguist;

    public EntireCommandStatus ProcessKey(KeyEventArgs e)
    {
      return _linguist.Feed(KeyToChar(e.KeyModifiers, e.Key));

    }

    public InputHandler(AliasCatalogue _aliasCatalogue)
    {
      _linguist = new Linguist(_aliasCatalogue);
    }

    public string CommandInfo()
    {
      return _linguist.CurrentCommandInfo();
    }

    public string GetStateText()
    {
      return _linguist.ModeString();
    }

    public Command? GetCommand()
    {
      Command? command = _linguist.TakeCommand();
      return command;
    }

    public CommandVisualState GetCommandVisualState(bool classic)
    {
      return _linguist.GetCommandVisualState(classic);
    }

    public event Action? QuitRequested
    {
      add => _linguist.QuitRequested += value;
      remove => _linguist.QuitRequested -= value;
    }

    public static char KeyToChar(
        KeyModifiers modifiers,
        Key key,
        bool capsLock = false)
    {
      int keyId = (int)key;

      bool ctrl = modifiers.HasFlag(KeyModifiers.Control);
      bool shift = modifiers.HasFlag(KeyModifiers.Shift);
      bool alt = modifiers.HasFlag(KeyModifiers.Alt);

      // CTRL combinations: reserved Unicode Private Use Area.
      if (ctrl)
      {
        if (alt && shift)
          return '\0'; // Unsupported combination.

        if (alt)
          return (char)(0xE200 + keyId);

        if (shift)
          return (char)(0xE100 + keyId);

        return InputKeyTokens.Control(key);
      }

      // Alt without Ctrl is currently unsupported.
      if (alt || modifiers.HasFlag(KeyModifiers.Meta))
        return '\0';

      if (key == Key.Tab && shift)
        return InputKeyTokens.ShiftTab;

      string k = key.ToString();

      // Letters: Shift XOR CapsLock determines capitalization.
      if (k.Length == 1 && k[0] >= 'A' && k[0] <= 'Z')
      {
        bool uppercase = shift ^ capsLock;

        return uppercase
          ? k[0]
          : char.ToLowerInvariant(k[0]);
      }

      // Number row.
      string normal = "0123456789";
      string shifted = ")!@#$%^&*(";

      if (k.Length == 2 && k[0] == 'D' &&
          k[1] >= '0' && k[1] <= '9')
      {
        int n = k[1] - '0';

        return shift ? shifted[n] : normal[n];
      }

      // Numpad numbers.
      if (k.Length == 7 && k.StartsWith("NumPad") &&
          k[6] >= '0' && k[6] <= '9')
      {
        return k[6];
      }

      // Special characters.
      return k switch
      {
        "Space" => ' ',
        "Escape" => InputKeyTokens.Escape,

        "OemTilde" => shift ? '~' : '`',
        "OemMinus" => shift ? '_' : '-',
        "OemPlus" => shift ? '+' : '=',
        "OemOpenBrackets" => shift ? '{' : '[',
        "OemCloseBrackets" => shift ? '}' : ']',
        "OemPipe" => shift ? '|' : '\\',
        "OemSemicolon" => shift ? ':' : ';',
        "OemQuotes" => shift ? '"' : '\'',
        "OemComma" => shift ? '<' : ',',
        "OemPeriod" => shift ? '>' : '.',
        "OemQuestion" => shift ? '?' : '/',

        // Basic control characters.
        "Enter" => '\n',
        "Tab" => '\t',
        "Back" => '\b',

        _ => '\0'
      };
    }

  }
}
