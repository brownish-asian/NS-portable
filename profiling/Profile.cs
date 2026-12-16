using System;
using System.Collections.Generic;
using System.Linq;

namespace navigationshurely.profiling;

/// <summary>A named profile directory containing each surface's .config file.</summary>
public sealed class Profile : StorageFacility
{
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
        foreach (UserInterface control in Enum.GetValues(typeof(UserInterface))) AddData(new Config(control));
    }
}
