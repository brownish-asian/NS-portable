namespace navigationshurely.profiling;

/// <summary>Data-only palette and geometry settings for a future terminal profile.</summary>
public sealed record TerminalProfile(
    string Foreground = "#FFFFFFFF",
    string Background = "#FF2E2E2E",
    string Border = "#FF6B6B6A",
    string Accent = "#FF54C8FF",
    double Width = 800,
    double Height = 450);
