using System;
using System.Collections.Generic;
using System.Linq;

namespace navigationshurely.profiling;

/// <summary>A named profile directory containing each surface's .config file.</summary>
public sealed class Profile : StorageFacility
{
    private readonly List<ImageDesign> _imageDesigns = new();

    /// <summary>The profile's currently selected background. Full file paths or builtin:&lt;asset&gt; tokens are supported.</summary>
    public string BackgroundImagePath { get; set; } = string.Empty;

    public IReadOnlyList<ImageDesign> ImageDesigns => _imageDesigns;

    public ImageDesign? FindImageDesign(string name) => _imageDesigns.FirstOrDefault(image =>
        string.Equals(image.Name, name, StringComparison.OrdinalIgnoreCase));

    public void SetImageDesign(string name, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Data.ValidateName(name);
        ImageDesign? existing = FindImageDesign(name);
        if (existing is null)
        {
            _imageDesigns.Add(new ImageDesign { Name = name, ImagePath = path });
            return;
        }
        existing.ImagePath = path;
    }

    public bool RemoveImageDesign(string name, out ImageDesign? removed)
    {
        removed = FindImageDesign(name);
        return removed is not null && _imageDesigns.Remove(removed);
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
        _imageDesigns.Clear();
        BackgroundImagePath = string.Empty;
        foreach (UserInterface control in Enum.GetValues(typeof(UserInterface))) AddData(new Config(control));
    }
}
