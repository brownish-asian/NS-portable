using System;
using System.IO;
using System.Text.Json;
using navigationshurely.persistence;

namespace navigationshurely.profiling;

/// <summary>Persistence boundary for the virtual filesystem and visual profiles.</summary>
public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };
    private readonly string _path;

    public ProfileStore() : this(Path.Combine(PersistencePaths.SettingsDirectory, "terminal-filesystem.json")) { }

    public ProfileStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public FileSystemSnapshot? Load()
    {
        if (!File.Exists(_path)) return null;
        // Deliberately allow IO/JSON errors to reach ProfileManager. The
        // store never deletes or silently overwrites a damaged snapshot.
        using FileStream stream = File.OpenRead(_path);
        return JsonSerializer.Deserialize<FileSystemSnapshot>(stream, Options);
    }

    public string? PreserveDamagedSnapshot()
    {
        if (!File.Exists(_path)) return null;
        string backup = _path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") + ".bak";
        try
        {
            File.Copy(_path, backup, overwrite: false);
            return backup;
        }
        catch
        {
            // The original remains untouched even when a backup cannot be made.
            return null;
        }
    }

    public void Save(FileSystemSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        string? directory = Path.GetDirectoryName(_path);
        if (string.IsNullOrWhiteSpace(directory)) throw new InvalidOperationException("The profile storage directory could not be resolved.");
        Directory.CreateDirectory(directory);
        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, snapshot, Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
