namespace navigationshurely.profiling;

/// <summary>
/// A profile-owned imported image. The portable renderer displays these as
/// image overlays and can also use them as background-cycle entries.
/// </summary>
public sealed class ImageDesign
{
    public string Name { get; set; } = string.Empty;
    public string ImagePath { get; set; } = string.Empty;
    public bool IncludeInBackgroundCycle { get; set; }

    // WPF DesignElement-compatible defaults for imported image overlays.
    public double Left { get; set; } = 120;
    public double Top { get; set; } = 120;
    public double Width { get; set; } = 400;
    public double Height { get; set; } = 250;
    public double Opacity { get; set; } = 1;
    public int ZIndex { get; set; } = 10;
}
