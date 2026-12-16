using System;
using System.Collections.Generic;
using System.Linq;

namespace navigationshurely.profiling;

/// <summary>A virtual directory. It never reads from or writes to the host filesystem.</summary>
public class StorageFacility : Data
{
    private readonly List<Data> _children = new();
    public IReadOnlyList<Data> Children => _children;
    public override string Title => "/" + Name;

    public StorageFacility(string name) : base(name) { }

    public override string Info => string.Join(Environment.NewLine, _children.Select(x => x.Title));

    public virtual void AddData(Data item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string key = GetStorageKey(item);
        ValidateName(key);

        for (StorageFacility? ancestor = this; ancestor != null; ancestor = ancestor.GetOwner() as StorageFacility)
            if (ReferenceEquals(ancestor, item))
                throw new InvalidOperationException("A directory cannot be placed inside itself.");

        Data? existing = GetData(key);
        if (ReferenceEquals(existing, item)) return;
        if (existing != null) throw new InvalidOperationException($"An item named '{key}' already exists.");

        if (item.GetOwner() is StorageFacility oldParent)
            oldParent.RemoveData(item);

        _children.Add(item);
        item.SetOwner(this);
    }

    public virtual bool RemoveData(Data item)
    {
        ArgumentNullException.ThrowIfNull(item);
        int index = _children.FindIndex(x => ReferenceEquals(x, item));
        if (index < 0) return false;
        _children.RemoveAt(index);
        if (ReferenceEquals(item.GetOwner(), this)) item.SetOwner(null);
        return true;
    }

    public bool RemoveData(string name)
    {
        Data? item = GetData(name);
        return item != null && RemoveData(item);
    }

    public Data? GetData(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return _children.FirstOrDefault(x => string.Equals(GetStorageKey(x), name, StringComparison.Ordinal));
    }

    public Config? AskForConfig(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return _children.OfType<Config>().FirstOrDefault(x =>
            string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(x.Title, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(x.Identifier.ToString(), name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(x.Identifier + ".config", name, StringComparison.OrdinalIgnoreCase));
    }
}
