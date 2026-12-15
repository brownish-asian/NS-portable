using System;
using System.IO;
using System.Text.Json;

namespace navigationshurely.security;

/// <summary>
/// One-way migration of an existing WPF admin grant. Only the identity field
/// is read, and it is accepted only when it matches this Windows account's
/// SID. WPF settings are never modified or used as Avalonia's live settings.
/// </summary>
public static class LegacyWindowsGrantImporter
{
    public static bool TryReadMatchingGrant(
        string currentIdentity,
        out string verifiedIdentity)
    {
        verifiedIdentity = string.Empty;

        if (!OperatingSystem.IsWindows() ||
            string.IsNullOrWhiteSpace(currentIdentity))
        {
            return false;
        }

        string localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            return false;

        string legacySettingsPath = Path.Combine(
            localAppData, "navigationshurely", "settings.json");

        if (!File.Exists(legacySettingsPath))
            return false;

        try
        {
            using JsonDocument document = JsonDocument.Parse(
                File.ReadAllText(legacySettingsPath));

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!string.Equals(
                    property.Name,
                    "AdminVerifiedUserIdentity",
                    StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? savedIdentity = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString()
                    : null;

                if (string.Equals(
                    savedIdentity,
                    currentIdentity,
                    StringComparison.Ordinal))
                {
                    verifiedIdentity = currentIdentity;
                    return true;
                }

                return false;
            }
        }
        catch (Exception)
        {
            // An unreadable legacy file must never block normal app startup.
        }

        return false;
    }
}
