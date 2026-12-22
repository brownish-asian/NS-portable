using System;
using System.Linq;

namespace navigationshurely.profiling;

/// <summary>Coordinates virtual profile loading, selection and durable snapshots.</summary>
public sealed class ProfileManager
{
    private readonly ProfileStore _store;

    public Librarian Librarian { get; }
    public Profile CurrentProfile => Librarian.CurrentProfile;
    public string? LoadWarning { get; }

    public ProfileManager(Librarian? librarian = null, ProfileStore? store = null)
    {
        Librarian = librarian ?? new Librarian("home");
        _store = store ?? new ProfileStore();
        try
        {
            FileSystemSnapshot? snapshot = _store.Load();
            if (snapshot != null)
            {
                bool keyboardFilesNeedMigration = ProfilesMissingKeyboardConfiguration(snapshot);
                Librarian.RestoreFileSystem(snapshot);
                if (keyboardFilesNeedMigration)
                {
                    try { _store.Save(Librarian.ExportFileSystem()); }
                    catch
                    {
                        // The migrated TextFile remains in the live profile and
                        // will be included in the next ordinary profile save.
                    }
                }
            }
        }
        catch (Exception ex)
        {
            string? backup = _store.PreserveDamagedSnapshot();
            LoadWarning = backup == null
                ? $"The saved terminal filesystem could not be restored: {ex.Message}. The original snapshot was left untouched."
                : $"The saved terminal filesystem could not be restored: {ex.Message}. A recovery copy was kept at '{backup}'.";
        }
    }

    public void Save() => _store.Save(Librarian.ExportFileSystem());
    public string Select(string name) => Librarian.SelectProfile(name);

    private static bool ProfilesMissingKeyboardConfiguration(FileSystemSnapshot snapshot)
    {
        FileSystemEntrySnapshot[] profiles = (snapshot.Entries ?? new())
            .Where(entry => string.Equals(entry.Kind, "profile", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return profiles.Length == 0 || profiles.Any(profile =>
            !(profile.Children ?? new()).Any(child =>
                string.Equals(child.Kind, "text", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(child.Name, Profile.KeyboardConfigurationFileName, StringComparison.Ordinal)));
    }
}
