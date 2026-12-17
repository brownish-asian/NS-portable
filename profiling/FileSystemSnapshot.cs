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
    public List<ImageDesignSnapshot> ImageDesigns { get; set; } = new();
    public List<FileSystemEntrySnapshot> Children { get; set; } = new();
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
