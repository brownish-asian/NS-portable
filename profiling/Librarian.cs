using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.RegularExpressions;

namespace navigationshurely.profiling;

/// <summary>
/// Owns the virtual /home tree, working directory, profiles and all file operations.
/// Paths are simulated; no operation in this class touches the host filesystem.
/// </summary>
public sealed class Librarian : StorageFacility
{
    private Profile _currentProfile;
    private StorageFacility _workingDirectory;

    public Profile CurrentProfile => _currentProfile;
    public event Action<Profile>? ProfileChanged;
    public event Action<Profile, string>? ProfileTextFileChanged;
    public void NotifyProfileChanged() => ProfileChanged?.Invoke(_currentProfile);

    public Librarian(string name = "home") : base(NormalizeRootName(name))
    {
        _currentProfile = new Profile("default_profile");
        AddData(_currentProfile);
        _workingDirectory = this;
    }

    public string WorkingDirectory() => GetPath(_workingDirectory);

    public string List(string? path = ".", bool showHidden = false, bool longFormat = false)
    {
        if (!TryResolve(path ?? ".", out Data? item, out string error)) return error;
        if (item is not StorageFacility directory) return item.Title;
        IEnumerable<Data> entries = directory.Children;
        if (!showHidden) entries = entries.Where(x => !x.Name.StartsWith(".", StringComparison.Ordinal));
        if (longFormat)
        {
            return string.Join(Environment.NewLine, entries.Select(entry =>
            {
                int size = entry switch { Config c => c.Info.Length, TextFile f => f.Content.Length, AnimationRule a => a.Info.Length, _ => 0 };
                return $"{(entry is StorageFacility ? 'd' : '-') } {size,8} {GetStorageKey(entry)}";
            }));
        }
        return string.Join(Environment.NewLine, entries.Select(x => x.Title));
    }

    public string Stat(string path)
    {
        if (!TryResolve(path, out Data? item, out string error)) return error;
        string kind = item switch { Profile => "profile", StorageFacility => "directory", Config => "configuration file", AnimationRule => "animation rule", TextFile => "text file", _ => "file" };
        int size = item switch { Config c => c.Info.Length, AnimationRule a => a.Info.Length, TextFile f => f.Content.Length, _ => 0 };
        return $"Name: {item.Name}\nTitle: {item.Title}\nType: {kind}\nPath: {GetPath(item)}\nSize: {size} bytes";
    }

    public string ChangeDirectory(string? path)
    {
        path = string.IsNullOrWhiteSpace(path) ? "~" : path;
        if (!TryResolve(path, out Data? item, out string error)) return error;
        if (item is not StorageFacility directory) return $"cd: '{path}' is not a directory.";
        _workingDirectory = directory;
        return string.Empty;
    }

    public string ListProfiles() => string.Join(Environment.NewLine,
        Children.OfType<Profile>().Select(x => ReferenceEquals(x, _currentProfile) ? $"{x.Name} (active)" : x.Name));

    public string CreateProfile(string name)
    {
        try
        {
            ValidateName(name);
            if (GetData(name) != null) return $"A profile or directory named '{name}' already exists.";
            AddData(new Profile(name));
            return string.Empty;
        }
        catch (Exception ex) { return $"mkprofile: {ex.Message}"; }
    }

    public string SelectProfile(string name)
    {
        if (GetData(name) is not Profile profile) return $"useprofile: Profile '{name}' does not exist.";
        bool changed = !ReferenceEquals(profile, _currentProfile);
        _currentProfile = profile;
        _workingDirectory = profile;
        if (changed) ProfileChanged?.Invoke(profile);
        return string.Empty;
    }

    public string ResetProfile(string? profileName = null)
    {
        Profile? profile = string.IsNullOrWhiteSpace(profileName)
            ? _currentProfile
            : Children.OfType<Profile>().FirstOrDefault(x => string.Equals(x.Name, profileName, StringComparison.OrdinalIgnoreCase));
        if (profile == null) return $"reset: Profile '{profileName}' does not exist.";
        bool cwdInside = IsWithin(_workingDirectory, profile);
        profile.ResetToDefaults();
        if (cwdInside) _workingDirectory = profile;
        ProfileChanged?.Invoke(_currentProfile);
        return $"reset: profile '{profile.Name}' restored to factory defaults.";
    }

    public string ResetFileSystem()
    {
        foreach (Data item in Children.ToList()) RemoveData(item);
        _currentProfile = new Profile("default_profile");
        AddData(_currentProfile);
        _workingDirectory = this;
        ProfileChanged?.Invoke(_currentProfile);
        return "reset: virtual filesystem restored to its factory baseline.";
    }

    public string CreateDirectory(string path, bool parents = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return "mkdir: missing directory name.";
        if (parents) return CreateDirectoryTree(path);
        if (!TryResolveParent(path, out StorageFacility? parent, out string name, out string error)) return $"mkdir: {error}";
        if (parent!.GetData(name) != null) return $"mkdir: '{path}' already exists.";
        try { parent.AddData(new StorageFacility(name)); return string.Empty; }
        catch (Exception ex) { return $"mkdir: {ex.Message}"; }
    }

    private string CreateDirectoryTree(string path)
    {
        if (!TryGetStartingDirectory(ref path, out StorageFacility? current, out string error)) return $"mkdir: {error}";
        foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..") { current = current!.GetOwner() as StorageFacility ?? this; continue; }
            Data? existing = current!.GetData(part);
            if (existing is StorageFacility nested) { current = nested; continue; }
            if (existing != null) return $"mkdir: '{part}' is not a directory.";
            try { var next = new StorageFacility(part); current.AddData(next); current = next; }
            catch (Exception ex) { return $"mkdir: {ex.Message}"; }
        }
        return string.Empty;
    }

    public string Touch(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "touch: missing file name.";
        if (TryResolve(path, out _, out _)) return string.Empty;
        if (!TryResolveParent(path, out StorageFacility? parent, out string name, out string error)) return $"touch: {error}";
        try
        {
            var file = new TextFile(name);
            parent!.AddData(file);
            NotifyProfileTextFileChanged(file);
            return string.Empty;
        }
        catch (Exception ex) { return $"touch: {ex.Message}"; }
    }

    public bool TryOpenForEditing(string path, out string content, out string error)
    {
        content = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "vim: missing filename.";
            return false;
        }

        if (TryResolve(path, out Data? item, out _))
        {
            if (item is StorageFacility)
            {
                error = $"vim: '{path}' is a directory.";
                return false;
            }
            if (item is TextFile file) { content = file.Content; return true; }
            if (item is Config config) { content = config.Info; return true; }
            error = $"vim: '{path}' is not an editable file.";
            return false;
        }

        if (!TryResolveParent(path, out StorageFacility? parent, out string name, out string parentError))
        {
            error = $"vim: {parentError}";
            return false;
        }
        if (parent!.GetData(name) is not null)
        {
            error = $"vim: '{path}' cannot be opened for editing.";
            return false;
        }

        // New files are only created when the user writes with :w.
        return true;
    }

    public bool TryReadFile(string path, out string content, out string error)
    {
        content = string.Empty; error = string.Empty;
        if (!TryResolve(path, out Data? item, out error)) return false;
        if (item is StorageFacility) { error = $"cat: '{path}' is a directory."; return false; }
        content = item switch { Config config => config.Info, TextFile file => file.Content, _ => item.Info };
        return true;
    }

    public string WriteFile(string path, string content, bool append = false)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (TryResolve(path, out Data? existing, out _))
        {
            try
            {
                if (existing is Config config) { config.ChangeInfo(append ? config.Info + "\n" + content : content); ProfileChanged?.Invoke(_currentProfile); return string.Empty; }
                if (existing is TextFile file) { file.Write(content, append); NotifyProfileTextFileChanged(file); return string.Empty; }
                return $"'{path}' is not a writable file.";
            }
            catch (Exception ex) { return $"write: {ex.Message}"; }
        }
        if (!TryResolveParent(path, out StorageFacility? parent, out string name, out string error)) return $"write: {error}";
        try
        {
            var file = new TextFile(name, content);
            parent!.AddData(file);
            NotifyProfileTextFileChanged(file);
            return string.Empty;
        }
        catch (Exception ex) { return $"write: {ex.Message}"; }
    }

    public string Remove(string path, bool recursive = false, bool force = false)
    {
        if (!TryResolve(path, out Data? item, out string error)) return force ? string.Empty : $"rm: {error}";
        if (ReferenceEquals(item, this)) return "rm: cannot remove the filesystem root.";
        if (item is Profile profile && ReferenceEquals(profile, _currentProfile)) return "rm: cannot remove the active profile.";
        if (item is Config && item.GetOwner() is Profile) return "rm: profile configuration files are required by the layout system.";
        if (item is TextFile requiredFile && item.GetOwner() is Profile &&
            string.Equals(requiredFile.Title, Profile.KeyboardConfigurationFileName, StringComparison.Ordinal))
            return "rm: keybindings.conf is required by the profile keyboard system.";
        if (item is TextFile requiredClickFile && item.GetOwner() is Profile &&
            string.Equals(requiredClickFile.Title, Profile.ClickConfigurationFileName, StringComparison.Ordinal))
            return "rm: click.conf is required by the profile click system.";
        if (item is StorageFacility directory && IsWithin(_workingDirectory, directory)) return "rm: cannot remove the current directory or one of its parents.";
        if (item is StorageFacility && !recursive) return $"rm: '{path}' is a directory. Use -r to remove it.";
        if (item.GetOwner() is not StorageFacility parent) return "rm: cannot find the containing directory.";
        parent.RemoveData(item);
        return string.Empty;
    }

    public string RemoveDirectory(string path)
    {
        if (!TryResolve(path, out Data? item, out string error)) return $"rmdir: {error}";
        if (ReferenceEquals(item, this)) return "rmdir: cannot remove the filesystem root.";
        if (item is not StorageFacility directory) return $"rmdir: '{path}' is not a directory.";
        if (directory.Children.Count != 0) return $"rmdir: '{path}' is not empty.";
        if (IsWithin(_workingDirectory, directory)) return "rmdir: cannot remove the current directory or one of its parents.";
        if (directory is Profile profile && ReferenceEquals(profile, _currentProfile)) return "rmdir: cannot remove the active profile.";
        (directory.GetOwner() as StorageFacility)?.RemoveData(directory);
        return string.Empty;
    }

    public string Copy(string sourcePath, string destinationPath, bool recursive = false)
    {
        if (!TryResolve(sourcePath, out Data? source, out string error)) return $"cp: {error}";
        if (ReferenceEquals(source, this)) return "cp: cannot copy the filesystem root.";
        if (source is StorageFacility sourceDirectory && !recursive)
            return "cp: omitting directory. Use -r to copy directories.";
        if (!TryGetDestination(source, destinationPath, out StorageFacility? destination, out string name, out error)) return $"cp: {error}";
        if (source is StorageFacility directory && IsWithin(destination!, directory))
            return "cp: cannot copy a directory into itself.";
        if (destination!.GetData(name) != null) return $"cp: destination '{name}' already exists.";
        try { destination.AddData(CloneData(source, name)); return string.Empty; }
        catch (Exception ex) { return $"cp: {ex.Message}"; }
    }

    private static Data CloneData(Data source, string newName)
    {
        switch (source)
        {
            case Profile profile:
                var copyProfile = new Profile(newName, false)
                {
                    BackgroundImagePath = profile.BackgroundImagePath
                };
                foreach (Data child in profile.Children) copyProfile.AddData(CloneData(child, GetStorageKey(child)));
                copyProfile.MarkAnimationDefaultsInitialized(profile.AnimationDefaultsInitialized);
                return copyProfile;
            case StorageFacility dir:
                var copyDir = new StorageFacility(newName);
                foreach (Data child in dir.Children) copyDir.AddData(CloneData(child, GetStorageKey(child)));
                return copyDir;
            case AnimationRule animation:
                return new AnimationRule(animation.Target, animation.Trigger, animation.Effect, animation.DurationMs);
            case Config config:
                var copyConfig = new Config(config.Identifier);
                copyConfig.ChangeInfo(config.Info);
                if (!string.Equals(copyConfig.Title, newName, StringComparison.Ordinal)) copyConfig.Rename(newName);
                return copyConfig;
            case DesignElement design: return design.Clone(newName);
            case TextFile file: return new TextFile(newName, file.Content);
            default: return new TextFile(newName, source.Info);
        }
    }

    public string Move(string sourcePath, string destinationPath)
    {
        if (!TryResolve(sourcePath, out Data? source, out string error)) return $"mv: {error}";
        if (ReferenceEquals(source, this)) return "mv: cannot move the filesystem root.";
        if (source is Profile active && ReferenceEquals(active, _currentProfile)) return "mv: cannot move the active profile.";
        if (source is Config && source.GetOwner() is Profile) return "mv: profile configuration files must remain in their profile root.";
        if (source is TextFile keyboardFile && source.GetOwner() is Profile &&
            string.Equals(keyboardFile.Title, Profile.KeyboardConfigurationFileName, StringComparison.Ordinal))
            return "mv: keybindings.conf must remain in its profile root.";
        if (source is TextFile clickFile && source.GetOwner() is Profile &&
            string.Equals(clickFile.Title, Profile.ClickConfigurationFileName, StringComparison.Ordinal))
            return "mv: click.conf must remain in its profile root.";
        if (source is StorageFacility sourceDir && IsWithin(_workingDirectory, sourceDir)) return "mv: cannot move the current directory or one of its parents.";
        if (!TryGetDestination(source, destinationPath, out StorageFacility? destination, out string name, out error)) return $"mv: {error}";
        Data? collision = destination!.GetData(name);
        if (collision != null && ReferenceEquals(collision, source)) return string.Empty;
        if (collision != null) return $"mv: destination '{name}' already exists.";
        if (source is StorageFacility directory && IsWithin(destination, directory))
            return "mv: cannot move a directory into itself.";
        if (source is Profile && !ReferenceEquals(destination, this))
            return "mv: profiles must remain directly under the filesystem root.";
        if (source.GetOwner() is not StorageFacility oldParent)
            return "mv: cannot find the original directory.";
        string oldName = GetStorageKey(source);
        try
        {
            oldParent.RemoveData(source);
            source.Rename(name);
            destination.AddData(source);
            return string.Empty;
        }
        catch (Exception ex)
        {
            try
            {
                source.Rename(oldName);
                oldParent.AddData(source);
            }
            catch { /* Preserve the original operation error. */ }
            return $"mv: {ex.Message}";
        }
    }

    public string Tree(string? path = ".")
    {
        if (!TryResolve(path ?? ".", out Data? item, out string error)) return $"tree: {error}";
        var lines = new List<string> { GetStorageKey(item) };
        if (item is StorageFacility directory) AppendTree(directory, 1, lines);
        return string.Join(Environment.NewLine, lines);
    }

    private static void AppendTree(StorageFacility directory, int depth, List<string> lines)
    {
        foreach (Data item in directory.Children)
        {
            lines.Add(new string(' ', depth * 4) +
                (item is StorageFacility ? item.Name + "/" : GetStorageKey(item)));
            if (item is StorageFacility nested) AppendTree(nested, depth + 1, lines);
        }
    }

    public string Find(string path = ".", string pattern = "*")
    {
        if (!TryResolve(path, out Data? start, out string error)) return error;
        var matches = new List<string>();
        FindRecursive(start!, matches, pattern);
        return string.Join(Environment.NewLine, matches);
    }

    private void FindRecursive(Data item, List<string> matches, string pattern)
    {
        if (WildcardMatches(pattern, item.Name) || WildcardMatches(pattern, item.Title))
            matches.Add(GetPath(item));
        if (item is not StorageFacility directory) return;
        foreach (Data child in directory.Children)
            FindRecursive(child, matches, pattern);
    }

    private static bool WildcardMatches(string pattern, string value)
    {
        string regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(value, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public IReadOnlyList<string> CompletePaths(string pathPrefix)
    {
        string normalized = (pathPrefix ?? string.Empty).Replace('\\', '/');
        if (normalized == "~") return new[] { "~/" };
        string dirPath, dirPrefix, partial;
        if (normalized.Length == 0) { dirPath = "."; dirPrefix = ""; partial = ""; }
        else if (normalized.EndsWith('/')) { dirPath = normalized.TrimEnd('/'); if (dirPath.Length == 0) dirPath = "/"; dirPrefix = normalized; partial = ""; }
        else
        {
            int slash = normalized.LastIndexOf('/');
            if (slash < 0) { dirPath = "."; dirPrefix = ""; partial = normalized; }
            else { dirPath = slash == 0 ? "/" : normalized[..slash]; dirPrefix = normalized[..(slash + 1)]; partial = normalized[(slash + 1)..]; }
        }
        if (!TryResolve(dirPath, out Data? item, out _) || item is not StorageFacility directory) return Array.Empty<string>();
        var results = new List<string>();
        if (partial.StartsWith(".", StringComparison.Ordinal))
        {
            if (".".StartsWith(partial, StringComparison.OrdinalIgnoreCase)) results.Add(dirPrefix + "./");
            if ("..".StartsWith(partial, StringComparison.OrdinalIgnoreCase)) results.Add(dirPrefix + "../");
        }
        foreach (Data child in directory.Children.OrderBy(GetStorageKey, StringComparer.OrdinalIgnoreCase))
        {
            string key = GetStorageKey(child);
            if (!key.StartsWith(partial, StringComparison.OrdinalIgnoreCase)) continue;
            results.Add(dirPrefix + key + (child is StorageFacility ? "/" : ""));
        }
        return results;
    }

    public IReadOnlyList<string> CompleteProfiles(string prefix) => Children.OfType<Profile>()
        .Where(x => x.Name.StartsWith(prefix ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(x => x.Name).ToList();

    public FileSystemSnapshot ExportFileSystem()
    {
        var snapshot = new FileSystemSnapshot { ActiveProfileName = _currentProfile.Name, WorkingDirectoryPath = GetPath(_workingDirectory) };
        foreach (Data child in Children) snapshot.Entries.Add(CreateSnapshot(child));
        return snapshot;
    }

    public void RestoreFileSystem(FileSystemSnapshot? snapshot)
    {
        if (snapshot == null) return;
        var staging = new StorageFacility(Name);
        foreach (FileSystemEntrySnapshot entry in snapshot.Entries ?? new()) staging.AddData(RestoreEntry(entry));
        Profile? active = staging.Children.OfType<Profile>().FirstOrDefault(x => string.Equals(x.Name, snapshot.ActiveProfileName, StringComparison.Ordinal))
            ?? staging.Children.OfType<Profile>().FirstOrDefault();
        if (active == null) { active = new Profile("default_profile"); staging.AddData(active); }
        foreach (Profile profile in staging.Children.OfType<Profile>()) EnsureConfigs(profile);
        foreach (Data old in Children.ToList()) RemoveData(old);
        foreach (Data restored in staging.Children.ToList()) AddData(restored);
        _currentProfile = Children.OfType<Profile>().First(x => x.Name == active.Name);
        _workingDirectory = _currentProfile;
        if (!string.IsNullOrWhiteSpace(snapshot.WorkingDirectoryPath) && TryResolve(snapshot.WorkingDirectoryPath, out Data? cwd, out _) && cwd is StorageFacility folder) _workingDirectory = folder;
        ProfileChanged?.Invoke(_currentProfile);
    }

    private static void EnsureConfigs(Profile profile)
    {
        foreach (UserInterface control in Enum.GetValues(typeof(UserInterface)))
            if (profile.AskForConfig(control.ToString()) == null) profile.AddData(new Config(control));

        // AliasBox is always intrinsically measured from its text. Older
        // snapshots stored a canvas-wide width, which made the hit/layout
        // surface much larger than the visible alias. Normalize that legacy
        // value when restoring a profile; subsequent saves persist Auto.
        Config aliasConfig = profile.GetControlConfig(UserInterface.AliasBox);
        if (!double.IsNaN(aliasConfig.Width))
            aliasConfig.Width = double.NaN;

        profile.EnsureKeyboardConfigurationFile();
        profile.EnsureClickConfigurationFile();
    }

    private void NotifyProfileTextFileChanged(TextFile file)
    {
        if (file.GetOwner() is Profile owner)
            ProfileTextFileChanged?.Invoke(owner, file.Title);
    }

    private static FileSystemEntrySnapshot CreateSnapshot(Data item)
    {
        var result = new FileSystemEntrySnapshot { Name = GetStorageKey(item) };
        switch (item)
        {
            case Profile profile:
                result.Kind = "profile";
                result.ProfileBackgroundImagePath = profile.BackgroundImagePath;
                result.AnimationDefaultsInitialized = profile.AnimationDefaultsInitialized;
                foreach (Data child in profile.Children) result.Children.Add(CreateSnapshot(child));
                break;
            case StorageFacility dir:
                result.Kind = "directory";
                foreach (Data child in dir.Children) result.Children.Add(CreateSnapshot(child));
                break;
            case Config config:
                result.Kind = "config"; result.ConfigIdentifier = config.Identifier.ToString(); result.Content = config.Info; break;
            case AnimationRule animation:
                result.Kind = "animation";
                result.Animation = new AnimationRuleSnapshot
                {
                    Target = animation.Target,
                    Trigger = animation.Trigger,
                    Effect = animation.Effect,
                    DurationMs = animation.DurationMs
                };
                break;
            case DesignElement design:
                result.Kind = "design"; result.Design = design.ToSnapshot(); break;
            case TextFile file:
                result.Kind = "text"; result.Content = file.Content; break;
            default:
                result.Kind = "text"; result.Content = item.Info; break;
        }
        return result;
    }

    private static Data RestoreEntry(FileSystemEntrySnapshot entry)
    {
        return entry.Kind switch
        {
            "profile" => RestoreDirectory(entry, true),
            "directory" => RestoreDirectory(entry, false),
            "config" => RestoreConfig(entry),
            "animation" => RestoreAnimationRule(entry),
            "design" => DesignElement.FromSnapshot(entry.Name, entry.Design ?? new DesignElementSnapshot()),
            "text" => new TextFile(entry.Name, entry.Content ?? string.Empty),
            _ => throw new InvalidOperationException($"Unknown filesystem entry type '{entry.Kind}'.")
        };
    }

    private static StorageFacility RestoreDirectory(FileSystemEntrySnapshot entry, bool profile)
    {
        StorageFacility directory = profile ? new Profile(entry.Name, false) : new StorageFacility(entry.Name);
        if (directory is Profile restoredProfile)
        {
            restoredProfile.BackgroundImagePath = entry.ProfileBackgroundImagePath ?? string.Empty;
            foreach (ImageDesignSnapshot image in entry.ImageDesigns ?? new())
            {
                if (string.IsNullOrWhiteSpace(image.Name) || string.IsNullOrWhiteSpace(image.ImagePath))
                    continue;
                var restoredImage = new DesignElement(image.Name, DesignKind.Image)
                {
                    ImagePath = image.ImagePath,
                    IncludeInBackgroundCycle = image.IncludeInBackgroundCycle,
                    Left = image.Left,
                    Top = image.Top,
                    Width = image.Width,
                    Height = image.Height,
                    Opacity = image.Opacity,
                    ZIndex = image.ZIndex
                };
                restoredProfile.AddData(restoredImage);
            }
        }
        foreach (FileSystemEntrySnapshot child in entry.Children ?? new()) directory.AddData(RestoreEntry(child));
        if (directory is Profile profileDirectory)
        {
            profileDirectory.MarkAnimationDefaultsInitialized(entry.AnimationDefaultsInitialized);
            profileDirectory.EnsureDefaultAnimations();
        }
        return directory;
    }

    private static AnimationRule RestoreAnimationRule(FileSystemEntrySnapshot entry)
    {
        AnimationRuleSnapshot snapshot = entry.Animation ?? throw new InvalidOperationException("Animation rule data is missing.");
        return new AnimationRule(snapshot.Target, snapshot.Trigger, snapshot.Effect, snapshot.DurationMs);
    }

    private static Config RestoreConfig(FileSystemEntrySnapshot entry)
    {
        if (!Enum.TryParse(entry.ConfigIdentifier, true, out UserInterface control) || !Enum.IsDefined(typeof(UserInterface), control))
            throw new InvalidOperationException($"Unknown saved control configuration '{entry.ConfigIdentifier}'.");
        var config = new Config(control); config.ChangeInfo(entry.Content ?? string.Empty);
        if (!string.Equals(config.Title, entry.Name, StringComparison.Ordinal)) config.Rename(entry.Name);
        return config;
    }

    private bool TryResolve(string? path, [NotNullWhen(true)] out Data? item, out string error)
    {
        item = null;
        error = string.Empty;
        if (!TryGetStartingDirectory(ref path, out StorageFacility? current, out error))
            return false;
        if (current is null)
        {
            error = "The starting directory could not be resolved.";
            return false;
        }

        string[] parts = (path ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        item = current;
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            if (part == ".")
            {
                item = current;
                continue;
            }

            if (part == "..")
            {
                current = current!.GetOwner() as StorageFacility ?? this;
                item = current;
                continue;
            }

            Data? next = current!.GetData(part);
            if (next == null)
            {
                item = null;
                error = $"'{part}' does not exist.";
                return false;
            }

            if (next is StorageFacility nested)
            {
                current = nested;
                item = nested;
            }
            else if (i == parts.Length - 1)
            {
                item = next;
            }
            else
            {
                item = null;
                error = $"'{part}' is not a directory.";
                return false;
            }
        }

        return item != null;
    }

    private bool TryGetStartingDirectory(ref string? path, [NotNullWhen(true)] out StorageFacility? start, out string error)
    {
        error = string.Empty; path = (path ?? string.Empty).Replace('\\', '/');
        if (string.Equals(path, Profile.KeyboardConfigurationFileName, StringComparison.Ordinal) ||
            string.Equals(path, Profile.ClickConfigurationFileName, StringComparison.Ordinal))
        {
            start = _currentProfile;
            return true;
        }
        if (string.IsNullOrWhiteSpace(path) || path == "~") { start = path == "~" || string.IsNullOrWhiteSpace(path) ? _currentProfile : _workingDirectory; path = string.Empty; return true; }
        string rootPath = Title;
        if (path == rootPath) { start = this; path = string.Empty; return true; }
        if (path.StartsWith(rootPath + "/", StringComparison.Ordinal)) { start = this; path = path[(rootPath.Length + 1)..]; return true; }
        if (path.StartsWith("~/", StringComparison.Ordinal)) { start = _currentProfile; path = path[2..]; return true; }
        if (path.StartsWith('~')) { start = null; error = $"Unknown home directory: '{path}'."; return false; }
        if (path.StartsWith('/')) { start = this; path = path.TrimStart('/'); return true; }
        start = _workingDirectory; return true;
    }

    private bool TryResolveParent(string path, [NotNullWhen(true)] out StorageFacility? parent, out string name, out string error)
    {
        parent = null; name = string.Empty; error = string.Empty;
        if (string.IsNullOrWhiteSpace(path)) { error = "missing path."; return false; }
        string normalized = path.Replace('\\', '/').TrimEnd('/');
        if (normalized.Length == 0) { error = "cannot use the filesystem root as a filename."; return false; }
        int slash = normalized.LastIndexOf('/');
        name = slash < 0 ? normalized : normalized[(slash + 1)..];
        string parentPath = slash < 0 ? "." : slash == 0 ? "/" : normalized[..slash];
        if (name is "." or ".." || string.IsNullOrWhiteSpace(name)) { error = "invalid filename."; return false; }
        if (!TryResolve(parentPath, out Data? parentData, out error)) return false;
        if (parentData is not StorageFacility folder) { error = $"'{parentPath}' is not a directory."; return false; }
        parent = folder; return true;
    }

    private bool TryGetDestination(Data source, string destinationPath, [NotNullWhen(true)] out StorageFacility? destination, out string name, out string error)
    {
        destination = null; name = string.Empty; error = string.Empty;
        bool trailingSlash = destinationPath.EndsWith('/') || destinationPath.EndsWith('\\');
        if (TryResolve(destinationPath, out Data? existing, out _))
        {
            if (existing is not StorageFacility folder) { error = $"destination '{destinationPath}' already exists."; return false; }
            destination = folder; name = GetStorageKey(source); return true;
        }
        if (trailingSlash) { error = $"destination directory '{destinationPath}' does not exist."; return false; }
        return TryResolveParent(destinationPath, out destination, out name, out error);
    }

    private string GetPath(Data item)
    {
        if (ReferenceEquals(item, this)) return Title;
        var segments = new Stack<string>();
        for (Data? current = item; current != null && !ReferenceEquals(current, this); current = current.GetOwner()) segments.Push(GetStorageKey(current));
        return Title + "/" + string.Join("/", segments);
    }

    private static bool IsWithin(StorageFacility directory, StorageFacility possibleAncestor)
    {
        for (StorageFacility? current = directory; current != null; current = current.GetOwner() as StorageFacility)
            if (ReferenceEquals(current, possibleAncestor)) return true;
        return false;
    }

    private static string NormalizeRootName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Root name cannot be empty.");
        string result = name.Replace('\\', '/').Trim('/');
        if (result.Length == 0 || result.Contains('/')) throw new ArgumentException("The root name must be a single directory name.");
        return result;
    }
}
