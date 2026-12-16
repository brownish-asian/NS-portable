using System;
using navigationshurely.profiling;
using navigationshurely.terminal;

namespace navigationshurely.layout;

/// <summary>Profile-aware positioning commands used by the terminal and layout editor.</summary>
public sealed class ShiftManager
{
    private readonly Librarian _librarian;
    public ShiftManager(Librarian librarian) => _librarian = librarian ?? throw new ArgumentNullException(nameof(librarian));

    public Config GetConfig(UserInterface control) => _librarian.CurrentProfile.GetControlConfig(control);

    public void SetPosition(UserInterface control, double? left, double? top) => GetConfig(control).SetPosition(left, top);

    public void Shift(UserInterface control, double? deltaX, double? deltaY)
    {
        if (!deltaX.HasValue && !deltaY.HasValue) throw new ArgumentException("At least one shift value must be supplied.");
        Config config = GetConfig(control);
        config.SetPosition(deltaX.HasValue ? config.Left + deltaX.Value : null,
            deltaY.HasValue ? config.Top + deltaY.Value : null);
    }

    public void SetLayout(UserInterface control, double left, double top, double width, double height) =>
        GetConfig(control).SetLayout(left, top, width, height);
}
