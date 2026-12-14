# Persistence

`SettingsGuy` owns the JSON settings snapshot. `PersistencePaths` resolves the
per-user folders for the current operating system. `AppSettings` contains only
state that the Avalonia build currently exposes.

## Locations

Settings are stored separately from the WPF build so the two applications do
not overwrite each other's `settings.json`:

- Windows: `%LOCALAPPDATA%/navigationshurely/avalonia/settings.json`
- macOS: `~/Library/Application Support/navigationshurely/avalonia/settings.json`
- Linux: `$XDG_CONFIG_HOME/navigationshurely/avalonia/settings.json`, falling
  back to `~/.config/navigationshurely/avalonia/settings.json`

Writable application data, including an imported `bible.db`, uses the normal
per-user data location:

- Windows: `%LOCALAPPDATA%/navigationshurely/`
- macOS: `~/Library/Application Support/navigationshurely/`
- Linux: `$XDG_DATA_HOME/navigationshurely/`, falling back to
  `~/.local/share/navigationshurely/`

## Persisted state

- Last book, chapter, and verse
- Last active translation
- Last preferred layout (`0` = Guided, `1` = Classic)
- Last bundled background asset
- Bookmark coordinates (`BookId`, `Chapter`, `VerseNumber`)

Unfinished commands, active search sessions, temporary UI visibility, and
navigation-mode/parser state are intentionally reset when the app starts.

Settings are written after completed commands and again when the main window
closes. Writes use a flushed temporary file followed by a same-directory
replacement. An unreadable settings file is copied to a timestamped
`.corrupt-*.json` backup before defaults are used.
