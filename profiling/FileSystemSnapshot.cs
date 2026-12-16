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
    public List<FileSystemEntrySnapshot> Children { get; set; } = new();
}
