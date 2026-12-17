using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Media.Imaging;
using navigationshurely.persistence;

namespace navigationshurely.profiling;

/// <summary>Stores validated user-imported images in the platform's writable app-data folder.</summary>
public static class ImageAssetStore
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };

    public static string AssetDirectory => Path.Combine(PersistencePaths.UserDataDirectory, "design-assets");

    public static bool IsImageFile(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path ?? string.Empty));

    public static string ImportFile(string sourcePath, string assetName)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new ArgumentException("An image file path is required.", nameof(sourcePath));

        string fullSource = Path.GetFullPath(sourcePath.Trim().Trim('\"'));
        if (!File.Exists(fullSource))
            throw new FileNotFoundException("The image file does not exist.", fullSource);
        string extension = Path.GetExtension(fullSource);
        if (!IsImageFile(fullSource))
            throw new NotSupportedException("Supported image types: PNG, JPG, BMP, GIF and WEBP.");

        // Decode before copying so corrupt or mislabelled files cannot break the UI.
        using (var validation = new Bitmap(fullSource))
        {
            if (validation.PixelSize.Width <= 0 || validation.PixelSize.Height <= 0)
                throw new InvalidDataException("The selected image has invalid dimensions.");
        }

        Directory.CreateDirectory(AssetDirectory);
        string destination = Path.Combine(AssetDirectory,
            $"{MakeSafeFileName(assetName)}_{Guid.NewGuid():N}{extension.ToLowerInvariant()}");
        File.Copy(fullSource, destination, overwrite: false);
        return destination;
    }

    public static string SaveBitmap(Bitmap bitmap, string assetName)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        Directory.CreateDirectory(AssetDirectory);
        string destination = Path.Combine(AssetDirectory,
            $"{MakeSafeFileName(assetName)}_{Guid.NewGuid():N}.png");
        using (FileStream stream = File.Create(destination))
            bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return destination;
    }

    public static void DeleteIfUnused(string? path, IEnumerable<Profile> profiles)
    {
        if (string.IsNullOrWhiteSpace(path) || IsReferenced(path, profiles))
            return;

        TryDeleteManagedAsset(path);
    }

    public static void CleanupUnusedAssets(IEnumerable<Profile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        if (!Directory.Exists(AssetDirectory))
            return;

        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Profile profile in profiles)
        {
            AddManagedPath(referenced, profile.BackgroundImagePath);
            foreach (DesignElement image in profile.ImageDesigns)
                AddManagedPath(referenced, image.ImagePath);
        }

        foreach (string file in Directory.EnumerateFiles(AssetDirectory))
        {
            try
            {
                string full = Path.GetFullPath(file);
                if (IsImageFile(full) && !referenced.Contains(full))
                    File.Delete(full);
            }
            catch
            {
                // Cleanup is best-effort; a locked asset can be removed next time.
            }
        }
    }

    private static bool IsReferenced(string path, IEnumerable<Profile> profiles)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch { return false; }

        foreach (Profile profile in profiles)
        {
            if (PathsEqual(profile.BackgroundImagePath, full))
                return true;
            if (profile.ImageDesigns.Any(image => PathsEqual(image.ImagePath, full)))
                return true;
        }
        return false;
    }

    private static bool PathsEqual(string? first, string second)
    {
        if (string.IsNullOrWhiteSpace(first)) return false;
        try { return string.Equals(Path.GetFullPath(first), second, StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(first, second, StringComparison.OrdinalIgnoreCase); }
    }

    private static void AddManagedPath(HashSet<string> paths, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetFullPath(AssetDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                paths.Add(full);
        }
        catch { }
    }

    private static void TryDeleteManagedAsset(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetFullPath(AssetDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                File.Delete(full);
        }
        catch { }
    }

    private static string MakeSafeFileName(string name)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        name = name.Replace(' ', '_');
        return string.IsNullOrWhiteSpace(name) ? "image" : name;
    }
}
