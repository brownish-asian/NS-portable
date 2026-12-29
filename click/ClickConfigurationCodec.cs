using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using navigationshurely.admininput;
using navigationshurely.profiling;

namespace navigationshurely.click;

/// <summary>Parses and serialises the profile-owned click.conf file.</summary>
public sealed class ClickConfigurationCodec
{
    private readonly Tokeniser _tokeniser = new();

    public const string DefaultContent =
        "# NavigationShurely Click Configuration\n" +
        "# One binding per control and mouse button. Later duplicate bindings are rejected.\n" +
        "# Syntax: bind <control> <left|right> <action> [argument]\n" +
        "# Actions: close | toggle-ui | toggle-hints | hide | switch-translation |\n" +
        "#          font-increase <amount> | font-decrease <amount> | open-terminal |\n" +
        "#          next-profile | switch-profile <profile-name>\n" +
        "# Controls: titlebox translationbox versebox aliasbox frequencybox hintbox\n" +
        "# Examples: bind titlebox left toggle-ui\n" +
        "#           bind titlebox right open-terminal\n" +
        "#           bind versebox left font-increase 2\n";

    public bool TryParse(string content, out IReadOnlyList<ClickBinding> bindings, out string error)
    {
        var parsed = new List<ClickBinding>();
        var keys = new HashSet<(UserInterface Control, ClickMouseButton Button)>();
        int lineNumber = 0;

        using var reader = new StringReader(content ?? string.Empty);
        while (reader.ReadLine() is string line)
        {
            lineNumber++;
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;

            if (!_tokeniser.TryTokenise(trimmed, out IReadOnlyList<Token> tokens, out string tokenError))
            {
                bindings = Array.Empty<ClickBinding>();
                error = $"Line {lineNumber}: {tokenError}";
                return false;
            }

            if (tokens.Count == 0)
                continue;
            if (tokens.Any(token => token.Type is not (TokenType.Word or TokenType.String)))
            {
                bindings = Array.Empty<ClickBinding>();
                error = $"Line {lineNumber}: directives cannot contain semicolons or redirection operators.";
                return false;
            }

            string[] values = tokens.Select(token => token.Value).ToArray();
            if (!values[0].Equals("bind", StringComparison.OrdinalIgnoreCase))
            {
                bindings = Array.Empty<ClickBinding>();
                error = $"Line {lineNumber}: expected 'bind' directive.";
                return false;
            }

            if (!TryCreateBinding(values.Skip(1).ToArray(), out ClickBinding? binding, out string directiveError))
            {
                bindings = Array.Empty<ClickBinding>();
                error = $"Line {lineNumber}: {directiveError}";
                return false;
            }

            var key = (binding!.Control, binding.Button);
            if (!keys.Add(key))
            {
                bindings = Array.Empty<ClickBinding>();
                error = $"Line {lineNumber}: '{ControlName(binding.Control)} {ButtonName(binding.Button)}' is already bound. Each control/button pair may appear only once.";
                return false;
            }

            parsed.Add(binding);
        }

        bindings = parsed.AsReadOnly();
        error = string.Empty;
        return true;
    }

    /// <summary>Parses the tokens following the `set` subcommand.</summary>
    public static bool TryCreateBinding(IReadOnlyList<string> values, out ClickBinding? binding, out string error)
    {
        binding = null;
        error = string.Empty;
        if (values is null || values.Count < 3)
        {
            error = "Expected: <control> <left|right> <action> [argument].";
            return false;
        }

        if (!TryParseControl(values[0], out UserInterface control))
        {
            error = $"Unknown click control '{values[0]}'. Expected titlebox, translationbox, versebox, aliasbox, frequencybox or hintbox.";
            return false;
        }

        if (!TryParseButton(values[1], out ClickMouseButton button))
        {
            error = $"Unknown mouse button '{values[1]}'. Use left or right.";
            return false;
        }

        string actionName = values[2].ToLowerInvariant();
        int expectedCount;
        ClickActionKind action;
        double? amount = null;
        string? profileName = null;

        switch (actionName)
        {
            case "close":
                action = ClickActionKind.CloseApplication; expectedCount = 3; break;
            case "toggle-ui":
                action = ClickActionKind.ToggleGlobalUi; expectedCount = 3; break;
            case "toggle-hints":
                action = ClickActionKind.ToggleHints; expectedCount = 3; break;
            case "hide":
                action = ClickActionKind.HideControl; expectedCount = 3; break;
            case "switch-translation":
                action = ClickActionKind.SwitchTranslation; expectedCount = 3; break;
            case "open-terminal":
                action = ClickActionKind.OpenTerminal; expectedCount = 3; break;
            case "next-profile":
                action = ClickActionKind.NextProfile; expectedCount = 3; break;
            case "font-increase":
            case "font-decrease":
                action = actionName == "font-increase" ? ClickActionKind.IncreaseFontSize : ClickActionKind.DecreaseFontSize;
                expectedCount = 4;
                if (values.Count >= 4)
                {
                    if (!TryParseAmount(values[3], out double parsedAmount))
                    {
                        error = "Font increments must be finite positive numbers from 0.1 to 100.";
                        return false;
                    }
                    amount = parsedAmount;
                }
                break;
            case "switch-profile":
                action = ClickActionKind.SwitchProfile; expectedCount = 4;
                if (values.Count >= 4)
                {
                    profileName = values[3];
                    if (string.IsNullOrWhiteSpace(profileName) || profileName is "." or ".." ||
                        profileName.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0)
                    {
                        error = "A profile name must be non-empty and cannot contain path separators.";
                        return false;
                    }
                }
                break;
            default:
                error = $"Unknown click action '{values[2]}'. Use close, toggle-ui, toggle-hints, hide, switch-translation, font-increase, font-decrease, open-terminal, next-profile or switch-profile.";
                return false;
        }

        if (values.Count != expectedCount)
        {
            error = action switch
            {
                ClickActionKind.IncreaseFontSize or ClickActionKind.DecreaseFontSize => "Font actions require exactly one increment amount.",
                ClickActionKind.SwitchProfile => "switch-profile requires exactly one profile name.",
                _ => "This action does not accept an additional argument."
            };
            return false;
        }

        binding = new ClickBinding(control, button, action, amount, profileName);
        return true;
    }

    public string Serialize(IEnumerable<ClickBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        var lines = new List<string> { DefaultContent.TrimEnd('\r', '\n') };
        foreach (ClickBinding binding in bindings
            .OrderBy(item => ControlName(item.Control), StringComparer.Ordinal)
            .ThenBy(item => item.Button))
        {
            string line = $"bind {ControlName(binding.Control)} {ButtonName(binding.Button)} {ActionName(binding.Action)}";
            if (binding.Amount.HasValue)
                line += " " + binding.Amount.Value.ToString("R", CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(binding.ProfileName))
                line += " " + QuoteIfNeeded(binding.ProfileName);
            lines.Add(line);
        }
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    public static bool TryParseControl(string value, out UserInterface control)
    {
        control = value?.Trim().ToLowerInvariant() switch
        {
            "titlebox" => UserInterface.TitleBox,
            "translationbox" => UserInterface.TranslationBox,
            "versebox" => UserInterface.VerseBox,
            "aliasbox" => UserInterface.AliasBox,
            "frequencybox" => UserInterface.FrequencyBox,
            "hintbox" => UserInterface.HintBox,
            _ => (UserInterface)(-1)
        };
        return Enum.IsDefined(typeof(UserInterface), control) &&
            control is UserInterface.TitleBox or UserInterface.TranslationBox or UserInterface.VerseBox or
                UserInterface.AliasBox or UserInterface.FrequencyBox or UserInterface.HintBox;
    }

    public static bool TryParseButton(string value, out ClickMouseButton button)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "left":
                button = ClickMouseButton.Left;
                return true;
            case "right":
                button = ClickMouseButton.Right;
                return true;
            default:
                button = default;
                return false;
        }
    }

    public static string ControlName(UserInterface control) => control switch
    {
        UserInterface.TitleBox => "titlebox",
        UserInterface.TranslationBox => "translationbox",
        UserInterface.VerseBox => "versebox",
        UserInterface.AliasBox => "aliasbox",
        UserInterface.FrequencyBox => "frequencybox",
        UserInterface.HintBox => "hintbox",
        _ => throw new ArgumentOutOfRangeException(nameof(control), control, "Unsupported click control.")
    };

    public static string ButtonName(ClickMouseButton button) => button.ToString().ToLowerInvariant();

    public static string ActionName(ClickActionKind action) => action switch
    {
        ClickActionKind.CloseApplication => "close",
        ClickActionKind.ToggleGlobalUi => "toggle-ui",
        ClickActionKind.ToggleHints => "toggle-hints",
        ClickActionKind.HideControl => "hide",
        ClickActionKind.SwitchTranslation => "switch-translation",
        ClickActionKind.IncreaseFontSize => "font-increase",
        ClickActionKind.DecreaseFontSize => "font-decrease",
        ClickActionKind.OpenTerminal => "open-terminal",
        ClickActionKind.NextProfile => "next-profile",
        ClickActionKind.SwitchProfile => "switch-profile",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unsupported click action.")
    };

    private static bool TryParseAmount(string value, out double amount)
    {
        bool parsed = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out amount);
        return parsed && double.IsFinite(amount) && amount is >= 0.1 and <= 100;
    }

    private static string QuoteIfNeeded(string value)
    {
        if (value.All(character =>
            !char.IsWhiteSpace(character) && character is not ('"' or '\\' or '\'' or ';' or '>')))
            return value;
        return "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}
