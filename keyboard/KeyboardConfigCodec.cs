using System;
using System.Collections.Generic;
using System.Linq;

namespace navigationshurely.keyboard;

/// <summary>A non-fatal configuration diagnostic associated with a source line.</summary>
public sealed record KeyboardConfigIssue(int LineNumber, string Message);

/// <summary>
/// Parsed keyboard configuration. An entry in Overrides means that the action
/// was explicitly mentioned in the file; an empty list is an explicit unbind.
/// </summary>
public sealed class KeyboardConfigParseResult
{
    public IReadOnlyDictionary<ActionId, IReadOnlyList<KeyBind>> Overrides { get; }
    public IReadOnlyList<KeyboardConfigIssue> Issues { get; }

    internal KeyboardConfigParseResult(
        IDictionary<ActionId, List<KeyBind>> overrides,
        IEnumerable<KeyboardConfigIssue> issues)
    {
        Overrides = overrides.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<KeyBind>)Array.AsReadOnly(pair.Value.ToArray()));
        Issues = issues.ToArray();
    }
}

/// <summary>
/// Parses and serializes the human-editable, profile-owned keybindings.conf
/// format. Parsing is deliberately tolerant: invalid lines are reported but
/// never cause the application or the active keyboard map to crash.
/// </summary>
public sealed class KeyboardConfigCodec
{
    public const string DefaultConfiguration =
        "# NavigationShurely Keyboard Configuration\n" +
        "# Lines: bind <action-id> <gesture> [context] | unbind <action-id>\n" +
        "# A bind directive replaces that action's factory bindings.\n" +
        "# Omit [context] to bind the gesture in every context available to the action.\n";

    private readonly ActionCatalog _catalog;

    public KeyboardConfigCodec(ActionCatalog? catalog = null)
    {
        _catalog = catalog ?? ActionCatalog.Default;
    }

    public KeyboardConfigParseResult Parse(string? content)
    {
        var overrides = new Dictionary<ActionId, List<KeyBind>>();
        var issues = new List<KeyboardConfigIssue>();
        string[] lines = (content ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        for (int index = 0; index < lines.Length; index++)
        {
            string source = lines[index];
            int comment = source.IndexOf('#');
            if (comment >= 0) source = source[..comment];
            string trimmed = source.Trim();
            if (trimmed.Length == 0) continue;

            string[] parts = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string directive = parts[0].ToLowerInvariant();
            if (directive is not ("bind" or "unbind"))
            {
                issues.Add(new KeyboardConfigIssue(index + 1,
                    $"Unknown directive '{parts[0]}'. Expected 'bind' or 'unbind'."));
                continue;
            }

            if (parts.Length < 2)
            {
                issues.Add(new KeyboardConfigIssue(index + 1, "A keyboard action identifier is required."));
                continue;
            }

            ActionDefinition? definition = _catalog.Find(parts[1]);
            if (definition is null)
            {
                issues.Add(new KeyboardConfigIssue(index + 1,
                    $"Unresolved action identifier '{parts[1]}'."));
                continue;
            }

            // The first recognised directive for an action suppresses its
            // factory mappings, even if the directive's remaining syntax or
            // gesture is malformed. This avoids silently substituting defaults.
            if (!overrides.TryGetValue(definition.Id, out List<KeyBind>? actionBindings))
            {
                actionBindings = new List<KeyBind>();
                overrides.Add(definition.Id, actionBindings);
            }

            int expectedMinimum = directive == "bind" ? 3 : 2;
            int expectedMaximum = directive == "bind" ? 4 : 2;
            if (parts.Length < expectedMinimum || parts.Length > expectedMaximum)
            {
                issues.Add(new KeyboardConfigIssue(index + 1,
                    directive == "bind"
                        ? "Expected: bind <action-id> <gesture> [context]."
                        : "Expected: unbind <action-id>."));
                continue;
            }

            if (directive == "unbind")
            {
                actionBindings.Clear();
                continue;
            }

            if (!GestureParser.TryParse(parts[2], out Gesture gesture))
            {
                issues.Add(new KeyboardConfigIssue(index + 1,
                    $"Malformed gesture '{parts[2]}'."));
                continue;
            }

            if (parts.Length == 4)
            {
                if (!Enum.TryParse(parts[3], ignoreCase: true, out Context context) ||
                    !Enum.IsDefined(typeof(Context), context))
                {
                    issues.Add(new KeyboardConfigIssue(index + 1,
                        $"Unknown keyboard context '{parts[3]}'."));
                    continue;
                }

                if (!definition.Contexts.Contains(context))
                {
                    issues.Add(new KeyboardConfigIssue(index + 1,
                        $"Action '{definition.Id}' is not available in context '{context}'."));
                    continue;
                }

                AddUnique(actionBindings, new KeyBind(context, gesture, definition.Id));
            }
            else
            {
                foreach (Context context in definition.Contexts)
                    AddUnique(actionBindings, new KeyBind(context, gesture, definition.Id));
            }
        }

        return new KeyboardConfigParseResult(overrides, issues);
    }

    /// <summary>
    /// Writes a canonical readable representation of explicit action overrides.
    /// Each emitted binding includes its context so context-specific factory
    /// behaviour (notably quantity aliases) survives a round trip exactly.
    /// </summary>
    public string Serialize(IReadOnlyDictionary<ActionId, IReadOnlyList<KeyBind>> overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        var lines = new List<string>
        {
            "# NavigationShurely Keyboard Configuration",
            "# bind <action-id> <gesture> [context] adds a binding; unbind clears an action.",
            "# Context names are optional when authoring a bind by hand.",
            string.Empty
        };

        foreach (ActionDefinition definition in _catalog.Definitions
            .OrderBy(item => item.Id.Value, StringComparer.Ordinal))
        {
            if (!overrides.TryGetValue(definition.Id, out IReadOnlyList<KeyBind>? bindings))
                continue;

            lines.Add($"unbind {definition.Id.Value}");
            foreach (KeyBind binding in bindings
                .OrderBy(item => item.Context)
                .ThenBy(item => GestureParser.Format(item.Gesture), StringComparer.Ordinal))
            {
                lines.Add($"bind {definition.Id.Value} {GestureParser.Format(binding.Gesture)} {binding.Context}");
            }

            lines.Add(string.Empty);
        }

        return string.Join(Environment.NewLine, lines).TrimEnd() + Environment.NewLine;
    }

    private static void AddUnique(List<KeyBind> bindings, KeyBind candidate)
    {
        if (!bindings.Any(existing =>
            existing.Context == candidate.Context &&
            existing.Gesture == candidate.Gesture &&
            existing.ActionId == candidate.ActionId))
        {
            bindings.Add(candidate);
        }
    }
}
