using System;
using navigationshurely.normalmodels;
using navigationshurely.data;
using navigationshurely.list;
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
    private readonly Linguist _linguist;

    public char ProcessKey(KeyEventArgs e)
    {
      // MainViewModel resolves configured semantic gestures first. This
      // conversion is only the fallback for ordinary text and legacy parser
      // input; it is not used to decide which action a gesture represents.
      return (KeyToChar(e.KeyModifiers, e.Key));

    }

    public InputHandler(Linguist linguist)
    {
      _linguist = linguist ?? throw new ArgumentNullException(nameof(linguist));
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

      bool ctrl = (modifiers & KeyModifiers.Control) != 0;
      bool shift = (modifiers & KeyModifiers.Shift) != 0;
      bool alt = (modifiers & KeyModifiers.Alt) != 0;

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
      if (alt || (modifiers & KeyModifiers.Meta) != 0)
        return '\0';

      if (key == Key.Enter)
      {
        return '\n';
      }

      if (key == Key.Tab && shift)
        return InputKeyTokens.ShiftTab;

      // Letters: Shift XOR CapsLock determines capitalization.
      char letter = key switch
      {
        Key.A => 'A', Key.B => 'B', Key.C => 'C', Key.D => 'D', Key.E => 'E',
        Key.F => 'F', Key.G => 'G', Key.H => 'H', Key.I => 'I', Key.J => 'J',
        Key.K => 'K', Key.L => 'L', Key.M => 'M', Key.N => 'N', Key.O => 'O',
        Key.P => 'P', Key.Q => 'Q', Key.R => 'R', Key.S => 'S', Key.T => 'T',
        Key.U => 'U', Key.V => 'V', Key.W => 'W', Key.X => 'X', Key.Y => 'Y',
        Key.Z => 'Z',
        _ => '\0'
      };

      if (letter != '\0')
      {
        bool uppercase = shift ^ capsLock;
        return uppercase ? letter : (char)(letter + ('a' - 'A'));
      }

      // Number row.
      char numberRowDigit = key switch
      {
        Key.D0 => '0', Key.D1 => '1', Key.D2 => '2', Key.D3 => '3', Key.D4 => '4',
        Key.D5 => '5', Key.D6 => '6', Key.D7 => '7', Key.D8 => '8', Key.D9 => '9',
        _ => '\0'
      };

      if (numberRowDigit != '\0')
      {
        return shift
          ? key switch
          {
            Key.D0 => ')', Key.D1 => '!', Key.D2 => '@', Key.D3 => '#', Key.D4 => '$',
            Key.D5 => '%', Key.D6 => '^', Key.D7 => '&', Key.D8 => '*', Key.D9 => '(',
            _ => numberRowDigit
          }
          : numberRowDigit;
      }

      // Numpad numbers.
      char numPadDigit = key switch
      {
        Key.NumPad0 => '0', Key.NumPad1 => '1', Key.NumPad2 => '2', Key.NumPad3 => '3',
        Key.NumPad4 => '4', Key.NumPad5 => '5', Key.NumPad6 => '6', Key.NumPad7 => '7',
        Key.NumPad8 => '8', Key.NumPad9 => '9',
        _ => '\0'
      };
      if (numPadDigit != '\0')
        return numPadDigit;

      // Special characters.
      return key switch
      {
        Key.Space => ' ',
        Key.Escape => InputKeyTokens.Escape,

        Key.OemTilde => shift ? '~' : '`',
        Key.OemMinus => shift ? '_' : '-',
        Key.OemPlus => shift ? '+' : '=',
        Key.OemOpenBrackets => shift ? '{' : '[',
        Key.OemCloseBrackets => shift ? '}' : ']',
        Key.OemPipe => shift ? '|' : '\\',
        Key.OemSemicolon => shift ? ':' : ';',
        Key.OemQuotes => shift ? '"' : '\'',
        Key.OemComma => shift ? '<' : ',',
        Key.OemPeriod => shift ? '>' : '.',
        Key.OemQuestion => shift ? '?' : '/',

        // Basic control characters.
        Key.Enter => '\n',
        Key.Tab => '\t',
        Key.Back => '\b',

        _ => '\0'
      };
    }

  }
}
