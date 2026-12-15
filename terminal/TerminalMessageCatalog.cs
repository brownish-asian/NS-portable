using System;

namespace navigationshurely.terminal;

/// <summary>
/// Shared terminal messages. The neofetch text is intentionally identical to
/// the WPF terminal, including its original recovery instructions.
/// </summary>
public static class TerminalMessageCatalog
{
    public static string NeofetchMessage => string.Join(
        Environment.NewLine,
        "Welcome to the NavigationShurely Admin Terminal.",
        "Please note that using this terminal may break the app.",
        "",
        "If the app crashes, press Windows Key + R, enter:",
        "%localappdata%\\navigationshurely",
        "Then delete settings.json to restore a clean default settings file.",
        "",
        "Use / rather than \\ in virtual terminal directory paths.",
        "",
        @" /\_/\",
        "( o.o )",
        " > ^ <",
        "",
        "Have a great day :)");
}
