using System;
using Avalonia.Controls;
using navigationshurely.profiling;

namespace navigationshurely.layout;

/// <summary>Identifies which persistence model owns a FreeMove target.</summary>
internal enum LayoutTargetCategory
{
    BuiltIn,
    CustomDesign
}

/// <summary>
/// Small view-side adapter joining a model identity to the Control that renders it.
/// LayoutManager owns interaction; the target only describes the object being edited.
/// </summary>
internal sealed class LayoutTarget
{
    public object Identity { get; }
    public string Name { get; }
    public Control Visual { get; }
    public LayoutTargetCategory Category { get; }
    public UserInterface? BuiltInControl { get; }
    public DesignElement? Design { get; }
    public double MinimumWidth { get; }
    public double MinimumHeight { get; }
    public Func<bool>? IsCurrent { get; }

    public bool IsCustomDesign => Category == LayoutTargetCategory.CustomDesign;

    private LayoutTarget(
        object identity,
        string name,
        Control visual,
        LayoutTargetCategory category,
        UserInterface? builtInControl,
        DesignElement? design,
        double minimumWidth,
        double minimumHeight,
        Func<bool>? isCurrent)
    {
        Identity = identity;
        Name = name;
        Visual = visual;
        Category = category;
        BuiltInControl = builtInControl;
        Design = design;
        MinimumWidth = minimumWidth;
        MinimumHeight = minimumHeight;
        IsCurrent = isCurrent;
    }

    public static LayoutTarget BuiltIn(
        UserInterface id,
        Control visual,
        double minimumWidth,
        double minimumHeight) => new(
            id, id.ToString(), visual, LayoutTargetCategory.BuiltIn, id, null,
            minimumWidth, minimumHeight, null);

    public static LayoutTarget CustomDesign(
        DesignElement design,
        Control visual,
        double minimumWidth,
        double minimumHeight,
        Func<bool> isCurrent) => new(
            design, design.Name, visual, LayoutTargetCategory.CustomDesign, null, design,
            minimumWidth, minimumHeight, isCurrent);
}
