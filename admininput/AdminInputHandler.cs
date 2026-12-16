using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using navigationshurely.terminal;

namespace navigationshurely.admininput;

/// <summary>
/// Handles terminal-level shortcuts only. Avalonia's TextBox owns text editing,
/// clipboard support, keyboard layouts, dead keys and IME composition.
/// </summary>
public sealed class AdminInputHandler
{
    public bool HandleKeyDown(KeyEventArgs e, TextBox input, TerminalViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(viewModel);

        if (viewModel.IsSecretInput)
        {
            if (e.Key == Key.Enter)
            {
                viewModel.SubmitCurrentInput();
                return true;
            }
            if (e.Key == Key.Escape ||
                (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control)))
            {
                viewModel.CancelSecretInput();
                return true;
            }
            // Never expose secret input to shell history or path completion.
            if (e.Key == Key.Tab || e.Key == Key.Up || e.Key == Key.Down ||
                (e.Key == Key.L && e.KeyModifiers.HasFlag(KeyModifiers.Control)))
                return true;
            return false;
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
        if (e.Key == Key.Up)
        {
            viewModel.NavigateHistory(-1);
            input.CaretIndex = input.Text?.Length ?? 0;
            return true;
        }
        if (e.Key == Key.Down)
        {
            viewModel.NavigateHistory(1);
            input.CaretIndex = input.Text?.Length ?? 0;
            return true;
        }
        if (e.Key == Key.Tab)
        {
            Complete(input, viewModel);
            return true;
        }
        if (e.Key == Key.L && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            viewModel.ClearTranscript();
            return true;
        }
        if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            viewModel.ClearInput();
            return true;
        }
        return false;
    }

    private static void Complete(TextBox input, TerminalViewModel viewModel)
    {
        string text = input.Text ?? string.Empty;
        int caret = input.CaretIndex;
        IReadOnlyList<string> candidates = viewModel.GetCompletions(text, caret, out int start);
        if (candidates.Count == 0) return;

        string partial = text[start..caret];
        string replacement = candidates.Count == 1 ? candidates[0] : CommonPrefix(candidates);
        if (replacement.Length > partial.Length)
        {
            string updated = text[..start] + replacement + text[caret..];
            input.Text = updated;
            input.CaretIndex = start + replacement.Length;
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
                char.ToUpperInvariant(prefix[length]) == char.ToUpperInvariant(values[i][length])) length++;
            prefix = prefix[..length];
        }
        return prefix;
    }
}
