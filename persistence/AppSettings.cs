using System.Collections.Generic;
using System.Text.Json.Serialization;
using navigationshurely.data;

namespace navigationshurely.persistence;

/// <summary>
/// The small set of preferences that the Avalonia build currently supports.
/// Keep this as data only; platform paths and file handling live elsewhere.
/// </summary>
public sealed class AppSettings
{
    public int LastBookNumber { get; set; } = 1;
    public int LastChapterNumber { get; set; } = 1;
    public int LastVerseNumber { get; set; } = 1;
    public int LastTranslationNumber { get; set; } = 1;

    // The WPF Layout enum used 0 = Guided and 1 = Classic. Keeping that
    // representation makes the preference straightforward to understand and
    // migrate without bringing the WPF project or enum into this build.
    public int LastPreferredLayout { get; set; } = 0;

    // Whether navigation suggestion lists (right and bottom) are enabled.
    public bool LastOptionsHint { get; set; } = true;

    /// <summary>Automatically rerun a valid search draft as the user edits it.</summary>
    public bool InstantSearchEnabled { get; set; }

    /// <summary>Allows the mouse wheel to navigate the current B/C/V mode.</summary>
    public bool ScrollWheelNavigationEnabled { get; set; }

    /// <summary>Whether verse text is automatically fitted to the verse box.</summary>
    public bool AutomaticVerseFittingEnabled { get; set; } = true;

    /// <summary>Last manually selected verse font size, used while fitting is manual.</summary>
    public double LastManualVerseFontSize { get; set; } = 90;

    /// <summary>Manual size adjustment applied on top of automatic fit results.</summary>
    public double VerseFontSizeAdjustment { get; set; }

    /// <summary>Multiplier applied to mouse-wheel Bible navigation steps (1-20).</summary>
    public int ScrollSpeed { get; set; } = 1;

    // Avalonia currently cycles through bundled assets only. Store the asset
    // name rather than an executable-relative or platform-specific file path.
    public string LastBackgroundAssetName { get; set; } = "dbw59.jpg";

    // Bookmarks intentionally store coordinates only, never Verse objects or
    // translated text. This matches the current Navigator data model.
    public Dictionary<int, VerseReference> LastMarks { get; set; } = new();

    /// <summary>Only user alias edits; built-in aliases remain compiled into the application.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AliasOverrides? AliasOverrides { get; set; }

    // Admin verification is tied to the current OS account identity. The
    // settings file itself lives in the OS user's private configuration folder.
    // The property name matches the WPF build for straightforward migration.
    public string AdminVerifiedUserIdentity { get; set; } = string.Empty;

    // Reserved for the later `passwd` / revocation workflow. Only salted hashes
    // are persisted; plaintext credentials must never enter AppSettings.
    public string AdminRevocationPasswordHash { get; set; } = string.Empty;
    public string AdminRevocationPasswordSalt { get; set; } = string.Empty;
}
