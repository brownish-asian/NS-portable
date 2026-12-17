using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using navigationshurely.terminal;

namespace navigationshurely.admininput;

/// <summary>
/// Owns terminal line editing and cursor placement. The focused Avalonia
/// terminal line is a display surface; all shell editing is performed here
/// so the prompt, input, and caret behave as one continuous terminal line.
/// TextInput events are still supplied by Avalonia, preserving keyboard-layout
/// and IME handling across Windows, macOS, and Linux.
/// </summary>
public sealed class AdminInputHandler
{
    public bool HandleKeyDown(KeyEventArgs e, TerminalViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(viewModel);

        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);

        if (control)
        {
            if (viewModel.IsSecretInput)
            {
                if (e.Key == Key.C)
                {
                    viewModel.CancelSecretInput();
                    return true;
                }
                return true;
            }

            switch (e.Key)
            {
                case Key.A: viewModel.MoveInputCursor(0); return true;
                case Key.E: viewModel.MoveInputCursor(viewModel.InputText.Length); return true;
                case Key.U: viewModel.DeleteInputToStart(); return true;
                case Key.K: viewModel.DeleteInputToEnd(); return true;
                case Key.W: viewModel.DeletePreviousInputWord(); return true;
                case Key.Left: viewModel.MoveInputToPreviousWord(); return true;
                case Key.Right: viewModel.MoveInputToNextWord(); return true;
                case Key.L: viewModel.ClearTranscript(); return true;
                case Key.C: viewModel.ClearInput(); return true;
            }
        }

        if (e.Key == Key.Enter)
        {
            viewModel.SubmitCurrentInput();
            return true;
        }

        if (e.Key == Key.Escape)
        {
            viewModel.ClearInput();
            return true;
        }

        if (e.Key == Key.Back)
        {
            viewModel.DeleteInputBackward();
            return true;
        }

        if (e.Key == Key.Delete)
        {
            viewModel.DeleteInputForward();
            return true;
        }

        if (e.Key == Key.Left)
        {
            viewModel.MoveInputCursor(viewModel.InputCursorPosition - 1);
            return true;
        }

        if (e.Key == Key.Right)
        {
            viewModel.MoveInputCursor(viewModel.InputCursorPosition + 1);
            return true;
        }

        if (e.Key == Key.Home)
        {
            viewModel.MoveInputCursor(0);
            return true;
        }

        if (e.Key == Key.End)
        {
            viewModel.MoveInputCursor(viewModel.InputText.Length);
            return true;
        }

        if (viewModel.IsSecretInput)
        {
            // Password prompts deliberately have no command history or shell
            // completion. The remaining edit/movement keys above still work.
            if (e.Key is Key.Tab or Key.Up or Key.Down)
                return true;
            return false;
        }

        if (e.Key == Key.Up)
        {
            viewModel.NavigateHistory(-1);
            return true;
        }

        if (e.Key == Key.Down)
        {
            viewModel.NavigateHistory(1);
            return true;
        }

        if (e.Key == Key.Tab)
        {
            Complete(viewModel);
            return true;
        }

        return false;
    }

    public bool HandleTextInput(string? text, TerminalViewModel viewModel)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (text.Any(char.IsControl)) return false;
        viewModel.InsertInputText(text);
        return true;
    }

    private static void Complete(TerminalViewModel viewModel)
    {
        string text = viewModel.InputText;
        int caret = viewModel.InputCursorPosition;
        IReadOnlyList<string> candidates = viewModel.GetCompletions(text, caret, out int start);
        if (candidates.Count == 0) return;

        string partial = text[start..caret];
        string replacement = candidates.Count == 1 ? candidates[0] : CommonPrefix(candidates);
        if (replacement.Length > partial.Length)
        {
            viewModel.ReplaceInputRange(start, caret, replacement);
        }
        else if (candidates.Count > 1)
        {
            viewModel.AddCompletionOutput(string.Join("    ", candidates));
        }
    }

    private static string CommonPrefix(IReadOnlyList<string> values)
    {
        string prefix = values[0];
        for (int i = 1; i < values.Count; i++)
        {
            int length = 0;
            while (length < prefix.Length && length < values[i].Length &&
                char.ToUpperInvariant(prefix[length]) == char.ToUpperInvariant(values[i][length]))
                length++;
            prefix = prefix[..length];
        }
        return prefix;
    }
}
