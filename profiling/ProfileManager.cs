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
        bool profileFilesNeedMigration = ProfilesMissingRequiredFiles(snapshot);
        Librarian.RestoreFileSystem(snapshot);
        if (profileFilesNeedMigration)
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

  private static bool ProfilesMissingRequiredFiles(FileSystemSnapshot snapshot)
  {
    FileSystemEntrySnapshot[] profiles = (snapshot.Entries ?? new())
      .Where(entry => string.Equals(entry.Kind, "profile", StringComparison.OrdinalIgnoreCase))
      .ToArray();
    return profiles.Length == 0 || profiles.Any(profile =>
        {
        var children = profile.Children ?? new();
        bool hasKeyboardFile = children.Any(child =>
            string.Equals(child.Kind, "text", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(child.Name, Profile.KeyboardConfigurationFileName, StringComparison.Ordinal));
        bool hasClickFile = children.Any(child =>
            string.Equals(child.Kind, "text", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(child.Name, Profile.ClickConfigurationFileName, StringComparison.Ordinal));
        bool hasHintBoxConfig = children.Any(child =>
            string.Equals(child.Kind, "config", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(child.ConfigIdentifier, nameof(UserInterface.HintBox), StringComparison.OrdinalIgnoreCase));
        FileSystemEntrySnapshot? aliasConfig = children.FirstOrDefault(child =>
            string.Equals(child.Kind, "config", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(child.ConfigIdentifier, nameof(UserInterface.AliasBox), StringComparison.OrdinalIgnoreCase));
        bool aliasWidthIsAuto = (aliasConfig?.Content ?? string.Empty)
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim())
        .Any(line => line.Equals("Width=Auto", StringComparison.OrdinalIgnoreCase));
        return !hasKeyboardFile || !hasClickFile || !hasHintBoxConfig || !aliasWidthIsAuto;
        });
  }
}
