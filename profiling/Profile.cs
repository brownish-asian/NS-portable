using System;
using System.Collections.Generic;
using System.Linq;

namespace navigationshurely.profiling;

/// <summary>A named profile directory containing each surface's .config file.</summary>
public sealed class Profile : StorageFacility
{

    /// <summary>The profile's currently selected background. Full file paths or builtin:&lt;asset&gt; tokens are supported.</summary>
    public string BackgroundImagePath { get; set; } = string.Empty;

    /// <summary>All custom visuals owned by this profile, stored as virtual filesystem children.</summary>
    public IReadOnlyList<DesignElement> Designs => Children.OfType<DesignElement>().ToList();

    /// <summary>Image-only projection retained for wallpaper/background-cycle workflows.</summary>
    public IReadOnlyList<DesignElement> ImageDesigns => Designs.Where(item => item.Kind == DesignKind.Image).ToList();

    public DesignElement? FindDesign(string name) => Designs.FirstOrDefault(item =>
        string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));

    public DesignElement? FindImageDesign(string name)
    {
        DesignElement? found = FindDesign(name);
        return found?.Kind == DesignKind.Image ? found : null;
    }

    public string AddDesign(DesignElement design)
    {
        ArgumentNullException.ThrowIfNull(design);
        if (FindDesign(design.Name) != null) return $"design: '{design.Name}' already exists.";
        try { AddData(design); return string.Empty; }
        catch (Exception ex) { return $"design: {ex.Message}"; }
    }

    public bool RemoveDesign(string name, out DesignElement? removed)
    {
        removed = FindDesign(name);
        return removed is not null && RemoveData(removed);
    }

    public override void AddData(Data item)
    {
        if (item is DesignElement design)
        {
            DesignElement? existing = FindDesign(design.Name);
            if (existing is not null && !ReferenceEquals(existing, design))
                throw new InvalidOperationException($"A design named '{design.Name}' already exists in this profile.");
        }
        base.AddData(item);
    }

    public void SetImageDesign(string name, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Data.ValidateName(name);
        DesignElement? existing = FindDesign(name);
        if (existing is not null)
        {
            if (existing.Kind != DesignKind.Image)
                throw new InvalidOperationException($"'{name}' already exists and is not an image design.");
            existing.ImagePath = path;
            return;
        }
        var image = new DesignElement(name, DesignKind.Image) { ImagePath = path };
        string result = AddDesign(image);
        if (!string.IsNullOrEmpty(result)) throw new InvalidOperationException(result);
    }

    public bool RemoveImageDesign(string name, out DesignElement? removed)
    {
        removed = FindImageDesign(name);
        return removed is not null && RemoveData(removed);
    }

    public Profile(string name) : this(name, true) { }

    internal Profile(string name, bool createDefaults) : base(name)
    {
        if (createDefaults) ResetToDefaults();
    }

    public Config GetControlConfig(UserInterface control) =>
        AskForConfig(control.ToString()) ?? throw new InvalidOperationException($"Profile '{Name}' has no configuration for '{control}'.");

    public IReadOnlyList<UserInterface> Configurations => Children.OfType<UserInterface>().ToList();

    public void ResetToDefaults()
    {
        foreach (Data item in Children.ToList()) RemoveData(item);
        BackgroundImagePath = string.Empty;
        foreach (UserInterface control in Enum.GetValues(typeof(UserInterface))) AddData(new Config(control));
    }
}
