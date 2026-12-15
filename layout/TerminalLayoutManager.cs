using System;
using Avalonia;
using Avalonia.Controls;

namespace navigationshurely.layout;

/// <summary>Places the terminal at the right edge of its owner's working area.</summary>
public sealed class TerminalLayoutManager
{
    public void PlaceWindow(Window terminal, Window? owner)
    {
        ArgumentNullException.ThrowIfNull(terminal);

        var screens = terminal.Screens;
        var screen = owner is null
            ? screens.Primary
            : screens.ScreenFromWindow(owner) ?? screens.Primary;

        if (screen is null)
            return;

        double scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
        int width = (int)System.Math.Round(terminal.Width * scaling);
        int height = (int)System.Math.Round(terminal.Height * scaling);
        PixelRect area = screen.WorkingArea;

        int left = area.Right - width;
        int top = area.Y + (area.Height - height) / 2;
        terminal.Position = new PixelPoint(left, top);
    }
}
