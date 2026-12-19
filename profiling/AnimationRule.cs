using System;
using System.Collections.Generic;
using System.Linq;
using navigationshurely.normalmodels;

namespace navigationshurely.profiling;

/// <summary>Connects a navigation state to a visual animation on one profile surface.</summary>
public sealed class AnimationRule : Data
{
    public static readonly IReadOnlyList<string> Effects =
        Array.AsReadOnly(new[] { "fade", "pulse", "zoom", "slide-left", "slide-right", "bounce", "rotate" });

    public string Target { get; }
    public string Trigger { get; }
    public string Effect { get; }
    public int DurationMs { get; }

    public AnimationRule(string target, string trigger, string effect, int durationMs)
        : base(BuildName(target, trigger))
    {
        if (string.IsNullOrWhiteSpace(effect))
            throw new ArgumentException("An animation effect is required.", nameof(effect));
        Target = target.Trim();
        Trigger = trigger.Trim().ToLowerInvariant();
        Effect = effect.Trim().ToLowerInvariant();

        if (Trigger != "all" && !Enum.GetNames(typeof(State)).Any(name =>
                name.Equals(Trigger, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Unknown animation trigger '{trigger}'.", nameof(trigger));
        if (!Effects.Contains(Effect, StringComparer.Ordinal))
            throw new ArgumentException($"Unknown animation effect '{effect}'.", nameof(effect));
        if (durationMs is < 50 or > 10000)
            throw new ArgumentOutOfRangeException(nameof(durationMs), "Animation duration must be between 50 and 10000 milliseconds.");
        DurationMs = durationMs;
    }

    public override string Info =>
        $"Target={Target}\nTrigger={Trigger}\nEffect={Effect}\nDurationMs={DurationMs}";

    private static string BuildName(string target, string trigger)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new ArgumentException("An animation target is required.", nameof(target));
        if (string.IsNullOrWhiteSpace(trigger))
            throw new ArgumentException("An animation trigger is required.", nameof(trigger));
        return $"{target.Trim()}__{trigger.Trim().ToLowerInvariant()}";
    }
}
