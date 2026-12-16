using System;

namespace navigationshurely.profiling;

/// <summary>Common node in the terminal's entirely in-memory filesystem.</summary>
public abstract class Data
{
    protected string _name;
    protected string _title;
    protected Data? owner;

    protected Data(string? name)
    {
        _name = name ?? string.Empty;
        _title = _name;
    }

    public virtual string Name => _name;
    public virtual string Title => _title;
    public virtual string Info => string.Empty;
    public Data? GetOwner() => owner;
    public virtual void SetOwner(Data? newOwner) => owner = newOwner;

    public virtual void Rename(string newName)
    {
        ValidateName(newName);
        _name = newName;
        _title = newName;
    }

    protected void SetFileName(string fileName)
    {
        ValidateName(fileName);
        int dot = fileName.LastIndexOf('.');
        _name = dot > 0 && dot < fileName.Length - 1 ? fileName[..dot] : fileName;
        _title = fileName;
    }

    internal static string GetStorageKey(Data item) =>
        item is StorageFacility ? item.Name : item.Title;

    internal static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A name cannot be empty.");
        if (name is "." or "..")
            throw new ArgumentException("'.' and '..' are reserved directory names.");
        if (name.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0)
            throw new ArgumentException("A name cannot contain directory separators.");
    }
}
