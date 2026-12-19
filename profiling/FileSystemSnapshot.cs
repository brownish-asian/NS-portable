using System.Collections.Generic;

namespace navigationshurely.profiling;

/// <summary>JSON-safe representation of the simulated terminal filesystem.</summary>
public sealed class FileSystemSnapshot
{
    public List<FileSystemEntrySnapshot> Entries { get; set; } = new();
    public string ActiveProfileName { get; set; } = "default_profile";
    public string WorkingDirectoryPath { get; set; } = string.Empty;
}

public sealed class FileSystemEntrySnapshot
{
    public string Kind { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string ConfigIdentifier { get; set; } = string.Empty;
    public string ProfileBackgroundImagePath { get; set; } = string.Empty;
    public bool AnimationDefaultsInitialized { get; set; }
    public List<ImageDesignSnapshot> ImageDesigns { get; set; } = new();
    public List<FileSystemEntrySnapshot> Children { get; set; } = new();
    public DesignElementSnapshot? Design { get; set; }
    public AnimationRuleSnapshot? Animation { get; set; }
}

public sealed class ImageDesignSnapshot
{
    public string Name { get; set; } = string.Empty;
    public string ImagePath { get; set; } = string.Empty;
    public bool IncludeInBackgroundCycle { get; set; }
    public double Left { get; set; } = 120;
    public double Top { get; set; } = 120;
    public double Width { get; set; } = 400;
    public double Height { get; set; } = 250;
    public double Opacity { get; set; } = 1;
    public int ZIndex { get; set; } = 10;
}

/// <summary>JSON-safe state for a custom visual; no Avalonia types are persisted.</summary>
public sealed class DesignElementSnapshot
{
    public string Kind { get; set; } = "Text";
    public double Left { get; set; } = 120;
    public double Top { get; set; } = 120;
    public double Width { get; set; } = 240;
    public double Height { get; set; } = 100;
    public double FontSize { get; set; } = 24;
    public double Opacity { get; set; } = 1;
    public double BorderThickness { get; set; } = 1;
    public double CornerRadius { get; set; }
    public double ShadowBlur { get; set; }
    public double ShadowDepth { get; set; } = 2;
    public int ZIndex { get; set; } = 10;
    public double Value { get; set; } = 50;
    public string Text { get; set; } = string.Empty;
    public string Foreground { get; set; } = "#FFFFFFFF";
    public string Background { get; set; } = "#00000000";
    public string Border { get; set; } = "#FFFFFFFF";
    public string ShadowColor { get; set; } = "#99000000";
    public string ImagePath { get; set; } = string.Empty;
    public bool IncludeInBackgroundCycle { get; set; }
}

/// <summary>JSON-safe state for a profile animation rule.</summary>
public sealed class AnimationRuleSnapshot
{
    public string Target { get; set; } = string.Empty;
    public string Trigger { get; set; } = string.Empty;
    public string Effect { get; set; } = string.Empty;
    public int DurationMs { get; set; } = 350;
}
