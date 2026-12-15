using System;
using Avalonia.Input;

namespace navigationshurely.admininput;

/// <summary>
/// Handles terminal-specific keyboard actions. Text editing itself is left to
/// Avalonia's native TextBox so IMEs, dead keys, keyboard layouts and macOS
/// text input behave correctly without a hand-written character map.
/// </summary>
public sealed class AdminInputHandler
{
    public bool HandleKeyDown(
        KeyEventArgs e,
        Action submit,
        Action clearInput)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(submit);
        ArgumentNullException.ThrowIfNull(clearInput);

        if (e.Key == Key.Enter)
        {
            submit();
            return true;
        }

        if (e.Key == Key.Escape)
        {
            clearInput();
            return true;
        }

        // Up/down history, completion, secret-input mode and Vim integration
        // are deliberately deferred until those terminal commands are ported.
        return false;
    }
}
