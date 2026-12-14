using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace navigationshurely.persistence;

/// <summary>
/// Loads and saves the Avalonia build's small settings snapshot.
/// The deliberately unusual saVe / loAd names are retained from the WPF app.
/// </summary>
public sealed class SettingsGuy
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string filePath;

    public SettingsGuy() : this(PersistencePaths.SettingsFilePath)
    {
    }

    // The optional path also makes this class easy to exercise in isolated tests.
    public SettingsGuy(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        this.filePath = Path.GetFullPath(filePath);
    }

    public void saVe(AppSettings guy)
    {
        ArgumentNullException.ThrowIfNull(guy);

        string? folderPath = Path.GetDirectoryName(filePath);
        if (string.IsNullOrWhiteSpace(folderPath))
            throw new InvalidOperationException("The settings directory could not be resolved.");

        Directory.CreateDirectory(folderPath);

        // A unique temporary file avoids collisions if two app instances save
        // at nearly the same time. It is kept beside settings.json so the final
        // move stays on the same volume and can be atomic.
        string temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                JsonSerializer.Serialize(stream, guy, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    public AppSettings loAd()
    {
        if (!File.Exists(filePath))
            return new AppSettings();

        try
        {
            string appJson = File.ReadAllText(filePath);
            return JsonSerializer.Deserialize<AppSettings>(appJson, JsonOptions)
                ?? new AppSettings();
        }
        catch (Exception ex)
        {
            // Preserve the original file before falling back to defaults. This
            // makes a damaged settings file recoverable rather than silently
            // replacing the user's only copy on the next save.
            TryPreserveUnreadableSettings();
            Debug.WriteLine($"Settings could not be loaded; defaults will be used: {ex}");
            return new AppSettings();
        }
    }

    private void TryPreserveUnreadableSettings()
    {
        try
        {
            string backupPath = filePath + ".corrupt-" +
                DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".json";
            File.Copy(filePath, backupPath, overwrite: false);
        }
        catch (Exception backupException)
        {
            Debug.WriteLine($"Could not preserve the unreadable settings file: {backupException}");
        }
    }
}
