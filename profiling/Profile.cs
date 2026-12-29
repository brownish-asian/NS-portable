using System;
using System.Collections.Generic;
using System.Linq;

namespace navigationshurely.profiling;

/// <summary>A named profile directory containing each surface's .config file.</summary>
public sealed class Profile : StorageFacility
{
    public const string KeyboardConfigurationFileName = "keybindings.conf";
    public const string ClickConfigurationFileName = "click.conf";
    private const string DefaultKeyboardConfiguration =
        "# NavigationShurely Keyboard Configuration\n" +
        "# Lines: bind <action-id> <gesture> [context] | unbind <action-id>\n";
    private const string DefaultClickConfiguration =
        "# NavigationShurely Click Configuration\n" +
        "# Syntax: bind <control> <left|right> <action> [argument]\n" +
        "# Controls: titlebox translationbox versebox aliasbox frequencybox hintbox\n" +
        "# Actions: close | toggle-ui | toggle-hints | hide | switch-translation |\n" +
        "#          font-increase <amount> | font-decrease <amount> | open-terminal |\n" +
        "#          next-profile | switch-profile <profile-name>\n" +
        "# Examples: bind titlebox left toggle-ui\n" +
        "#           bind titlebox right open-terminal\n" +
        "#           bind versebox left font-increase 2\n";

    /// <summary>The profile-owned, human-editable keyboard configuration file.</summary>
    public TextFile KeyboardConfigurationFile
    {
        get
        {
            if (GetData(KeyboardConfigurationFileName) is TextFile existing)
                return existing;

            Data? conflictingEntry = GetData(KeyboardConfigurationFileName);
            if (conflictingEntry is not null)
                RemoveData(conflictingEntry);

            var created = new TextFile(KeyboardConfigurationFileName, DefaultKeyboardConfiguration);
            AddData(created);
            return created;
        }
    }

    /// <summary>Ensures legacy snapshots and profile resets own the keyboard file.</summary>
    internal void EnsureKeyboardConfigurationFile() => _ = KeyboardConfigurationFile;

    /// <summary>The profile-owned, human-editable left/right click configuration.</summary>
    public TextFile ClickConfigurationFile
    {
        get
        {
            if (GetData(ClickConfigurationFileName) is TextFile existing)
                return existing;

            Data? conflictingEntry = GetData(ClickConfigurationFileName);
            if (conflictingEntry is not null)
                RemoveData(conflictingEntry);

            var created = new TextFile(ClickConfigurationFileName, DefaultClickConfiguration);
            AddData(created);
            return created;
        }
    }

    internal void EnsureClickConfigurationFile() => _ = ClickConfigurationFile;

    /// <summary>The profile's currently selected background. Full file paths or builtin:&lt;asset&gt; tokens are supported.</summary>
    public string BackgroundImagePath { get; set; } = string.Empty;

    /// <summary>Distinguishes an intentionally cleared animation set from an older snapshot without animation support.</summary>
    public bool AnimationDefaultsInitialized { get; private set; }

    internal void MarkAnimationDefaultsInitialized(bool value) => AnimationDefaultsInitialized = value;

    private IReadOnlyList<AnimationRule>? _animationRulesCache;

    // Animation rules are consulted on every completed navigation command.
    // Materialise them only when the profile's rule set changes, not for each
    // key-repeat event.
    public IReadOnlyList<AnimationRule> AnimationRules =>
        _animationRulesCache ??= Array.AsReadOnly(Children.OfType<AnimationRule>().ToArray());

    /// <summary>All custom visuals owned by this profile, stored as virtual filesystem children.</summary>
    public IReadOnlyList<DesignElement> Designs => Children.OfType<DesignElement>().ToList();

    /// <summary>Image-only projection retained for wallpaper/background-cycle workflows.</summary>
    public IReadOnlyList<DesignElement> ImageDesigns => Designs.Where(item => item.Kind == DesignKind.Image).ToList();

    public AnimationRule? FindAnimationRule(string target, string trigger) => AnimationRules.FirstOrDefault(rule =>
        string.Equals(rule.Target, target, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(rule.Trigger, trigger, StringComparison.OrdinalIgnoreCase));

    public void SetAnimationRule(AnimationRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        AnimationRule? existing = FindAnimationRule(rule.Target, rule.Trigger);
        if (existing is not null) RemoveData(existing);
        AddData(rule);
        AnimationDefaultsInitialized = true;
    }

    public bool RemoveAnimationRule(string target, string? trigger = null)
    {
        List<AnimationRule> matches = AnimationRules.Where(rule =>
            string.Equals(rule.Target, target, StringComparison.OrdinalIgnoreCase) &&
            (trigger is null || string.Equals(rule.Trigger, trigger, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (AnimationRule rule in matches) RemoveData(rule);
        AnimationDefaultsInitialized = true;
        return matches.Count > 0;
    }

    /// <summary>Applies factory list animations only for new profiles or legacy snapshots.</summary>
    internal void EnsureDefaultAnimations()
    {
        if (AnimationDefaultsInitialized) return;
        AddData(new AnimationRule("rightlist", "all", "fade", 220));
        AddData(new AnimationRule("bottomlist", "all", "fade", 180));
        AnimationDefaultsInitialized = true;
    }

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
        if (item is AnimationRule)
            _animationRulesCache = null;
    }

    public override bool RemoveData(Data item)
    {
        bool removed = base.RemoveData(item);
        if (removed && item is AnimationRule)
            _animationRulesCache = null;
        return removed;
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

    public IReadOnlyList<UserInterface> Configurations => Children.OfType<Config>().Select(config => config.Identifier).ToList();

    public void ResetToDefaults()
    {
        foreach (Data item in Children.ToList()) RemoveData(item);
        BackgroundImagePath = string.Empty;
        foreach (UserInterface control in Enum.GetValues(typeof(UserInterface))) AddData(new Config(control));
        AnimationDefaultsInitialized = false;
        EnsureDefaultAnimations();
        EnsureKeyboardConfigurationFile();
        EnsureClickConfigurationFile();
    }
}
