using System;

namespace navigationshurely.terminal;

/// <summary>Startup text shared by a fresh terminal session and `neofetch`.</summary>
public static class TerminalMessageCatalog
{
    public static string NeofetchMessage => string.Join(
        Environment.NewLine,
        "Welcome to the NavigationShurely Admin Terminal.",
        "Please note that using this terminal may break the app.",
        "This shell uses a simulated filesystem; it cannot browse or alter your real files.",
        "Profile snapshots are stored in the app's per-user configuration directory.",
        "Use / rather than \\ in virtual terminal paths.",
        "",
        @" /\_/\",
        "( o.o )",
        " > ^ <",
        "",
        "Have a great day :)");
}
