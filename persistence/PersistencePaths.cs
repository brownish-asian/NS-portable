using System;
using System.IO;

namespace navigationshurely.persistence;

/// <summary>
/// Resolves per-user storage locations using the conventions of each desktop
/// operating system. Settings and writable application data have separate
/// roots on Linux (XDG_CONFIG_HOME vs XDG_DATA_HOME).
/// </summary>
public static class PersistencePaths
{
    private const string ApplicationFolderName = "navigationshurely";

    /// <summary>
    /// Settings live in a platform's normal configuration location. The extra
    /// "avalonia" directory keeps this build from overwriting the WPF build's
    /// existing settings.json when both are installed on Windows.
    /// </summary>
    public static string SettingsDirectory => Path.Combine(
        GetConfigurationRoot(), ApplicationFolderName, "avalonia");

    public static string SettingsFilePath => Path.Combine(
        SettingsDirectory, "settings.json");

    /// <summary>
    /// Writable app data (including an imported bible.db) lives in the normal
    /// per-user data/support location for the current operating system.
    /// </summary>
    public static string UserDataDirectory => Path.Combine(
        GetDataRoot(), ApplicationFolderName);

    private static string GetConfigurationRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            return FirstUsablePath(
                Environment.GetEnvironmentVariable("LOCALAPPDATA"),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }

        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(GetHomeDirectory(), "Library", "Application Support");
        }

        // Linux follows the XDG Base Directory specification. Ignore a
        // relative XDG_CONFIG_HOME value, as the specification requires an
        // absolute path.
        string? xdgConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdgConfigHome) && Path.IsPathFullyQualified(xdgConfigHome))
            return Path.GetFullPath(xdgConfigHome);

        return Path.Combine(GetHomeDirectory(), ".config");
    }

    private static string GetDataRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            return FirstUsablePath(
                Environment.GetEnvironmentVariable("LOCALAPPDATA"),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }

        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(GetHomeDirectory(), "Library", "Application Support");
        }

        string? xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdgDataHome) && Path.IsPathFullyQualified(xdgDataHome))
            return Path.GetFullPath(xdgDataHome);

        return Path.Combine(GetHomeDirectory(), ".local", "share");
    }

    private static string GetHomeDirectory()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
            return home;

        string? homeVariable = Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrWhiteSpace(homeVariable))
            return homeVariable;

        throw new InvalidOperationException("The current user's home directory could not be resolved.");
    }

    private static string FirstUsablePath(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
                return Path.GetFullPath(candidate);
        }

        throw new InvalidOperationException("A per-user application data directory could not be resolved.");
    }
}
