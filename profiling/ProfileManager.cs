using System;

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
            if (snapshot != null) Librarian.RestoreFileSystem(snapshot);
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
}
