using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace navigationshurely.Views;

/// <summary>Small UI-thread animation runner that does not require platform animation packages.</summary>
internal sealed class ControlAnimator : IDisposable
{
    private sealed class AnimationRun
    {
        public required Control Control { get; init; }
        public required long StartedAtTimestamp { get; init; }
        public required int DurationMs { get; init; }
        public required string Effect { get; init; }
        public required double BaseOpacity { get; init; }
        public required ITransform? OriginalTransform { get; init; }
        public required RelativePoint OriginalTransformOrigin { get; init; }
        public required bool IsExit { get; init; }
        public Action? Completed { get; init; }
        public Transform? EffectTransform { get; init; }
    }

    private readonly Dictionary<Control, AnimationRun> _active = new();
    // Reused scratch storage avoids allocating an AnimationRun[] on every
    // 16 ms tick. Completed runs are removed only after the dictionary has
    // finished being enumerated.
    private readonly List<AnimationRun> _completedThisTick = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private bool _disposed;

    public ControlAnimator() => _timer.Tick += OnTimerTick;

    public void Animate(Control control, string effect, int durationMs) =>
        StartAnimation(control, effect, durationMs, isExit: false, completed: null);

    public void AnimateOut(Control control, string effect, int durationMs, Action completed) =>
        StartAnimation(control, effect, durationMs, isExit: true, completed);

    public bool IsAnimating(Control control) => _active.ContainsKey(control);

    public bool IsAnimatingOut(Control control) =>
        _active.TryGetValue(control, out AnimationRun? run) && run.IsExit;

    public void Cancel(Control control)
    {
        if (!_active.Remove(control, out AnimationRun? existing)) return;
        Restore(existing);
        if (_active.Count == 0)
            _timer.Stop();
    }

    private void StartAnimation(Control control, string effect, int durationMs, bool isExit, Action? completed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (durationMs is < 50 or > 10000) return;
        Cancel(control);

        Transform? effectTransform = CreateTransform(effect);
        ITransform? originalTransform = control.RenderTransform;
        if (effectTransform is not null)
        {
            // Keep any layout/editor transform already attached to the surface.
            if (originalTransform is Transform baseTransform)
            {
                var group = new TransformGroup();
                group.Children.Add(baseTransform);
                group.Children.Add(effectTransform);
                control.RenderTransform = group;
            }
            else
            {
                control.RenderTransform = effectTransform;
            }
        }

        RelativePoint originalOrigin = control.RenderTransformOrigin;
        if (effect is "zoom" or "bounce" or "rotate")
            control.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);

        var run = new AnimationRun
        {
            Control = control,
            StartedAtTimestamp = Stopwatch.GetTimestamp(),
            DurationMs = durationMs,
            Effect = effect,
            BaseOpacity = control.Opacity,
            OriginalTransform = originalTransform,
            OriginalTransformOrigin = originalOrigin,
            EffectTransform = effectTransform,
            IsExit = isExit,
            Completed = completed
        };
        _active[control] = run;
        ApplyFrame(run, 0);
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    private static Transform? CreateTransform(string effect) => effect switch
    {
        "zoom" => new ScaleTransform(0.82, 0.82),
        "slide-left" => new TranslateTransform(32, 0),
        "slide-right" => new TranslateTransform(-32, 0),
        "bounce" => new TranslateTransform(0, 0),
        "rotate" => new RotateTransform(0),
        _ => null
    };

    private void OnTimerTick(object? sender, EventArgs e)
    {
        _completedThisTick.Clear();

        foreach (KeyValuePair<Control, AnimationRun> pair in _active)
        {
            AnimationRun run = pair.Value;
            if (!_active.TryGetValue(run.Control, out AnimationRun? current) || !ReferenceEquals(current, run))
                continue;

            double progress = Math.Clamp(
                Stopwatch.GetElapsedTime(run.StartedAtTimestamp).TotalMilliseconds / run.DurationMs,
                0,
                1);
            ApplyFrame(run, progress);
            if (progress >= 1)
            {
                Restore(run);
                _completedThisTick.Add(run);
            }
        }

        for (int i = 0; i < _completedThisTick.Count; i++)
        {
            AnimationRun run = _completedThisTick[i];
            if (_active.TryGetValue(run.Control, out AnimationRun? current) && ReferenceEquals(current, run))
            {
                _active.Remove(run.Control);
                run.Completed?.Invoke();
            }
        }

        _completedThisTick.Clear();

        if (_active.Count == 0)
            _timer.Stop();
    }

    private static void ApplyFrame(AnimationRun run, double progress)
    {
        double eased = 1 - Math.Pow(1 - progress, 3); // ease-out cubic
        if (run.IsExit)
        {
            ApplyExitFrame(run, eased);
            return;
        }

        switch (run.Effect)
        {
            case "fade":
                run.Control.Opacity = run.BaseOpacity * (0.15 + 0.85 * eased);
                break;
            case "pulse":
                double pulseProgress = progress <= 0.5 ? progress * 2 : (1 - progress) * 2;
                double pulseEased = 1 - Math.Pow(1 - pulseProgress, 3);
                run.Control.Opacity = run.BaseOpacity * (1 - 0.55 * pulseEased);
                break;
            case "zoom":
                if (run.EffectTransform is ScaleTransform scale)
                {
                    double value = 0.82 + 0.18 * eased;
                    scale.ScaleX = value;
                    scale.ScaleY = value;
                }
                break;
            case "slide-left":
            case "slide-right":
                if (run.EffectTransform is TranslateTransform slide)
                {
                    double start = run.Effect.Equals("slide-left", StringComparison.Ordinal) ? 32 : -32;
                    slide.X = start * (1 - eased);
                }
                break;
            case "bounce":
                if (run.EffectTransform is TranslateTransform bounce)
                    bounce.Y = 22 * EaseOutBounce(progress <= 0.5 ? progress * 2 : (1 - progress) * 2);
                break;
            case "rotate":
                if (run.EffectTransform is RotateTransform rotate)
                    rotate.Angle = 360 * eased;
                break;
        }
    }

    private static void ApplyExitFrame(AnimationRun run, double eased)
    {
        switch (run.Effect)
        {
            case "slide-left":
                if (run.EffectTransform is TranslateTransform left) left.X = 32 * eased;
                break;
            case "slide-right":
                if (run.EffectTransform is TranslateTransform right) right.X = -32 * eased;
                break;
            case "zoom":
                if (run.EffectTransform is ScaleTransform scale)
                {
                    scale.ScaleX = 1 - 0.18 * eased;
                    scale.ScaleY = 1 - 0.18 * eased;
                }
                run.Control.Opacity = run.BaseOpacity * (1 - eased);
                break;
            default:
                run.Control.Opacity = run.BaseOpacity * (1 - eased);
                break;
        }
    }

    private static double EaseOutBounce(double value)
    {
        const double n1 = 7.5625;
        const double d1 = 2.75;
        if (value < 1 / d1) return n1 * value * value;
        if (value < 2 / d1)
        {
            value -= 1.5 / d1;
            return n1 * value * value + 0.75;
        }
        if (value < 2.5 / d1)
        {
            value -= 2.25 / d1;
            return n1 * value * value + 0.9375;
        }
        value -= 2.625 / d1;
        return n1 * value * value + 0.984375;
    }

    private static void Restore(AnimationRun run)
    {
        run.Control.Opacity = run.BaseOpacity;
        run.Control.RenderTransform = run.OriginalTransform;
        run.Control.RenderTransformOrigin = run.OriginalTransformOrigin;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
        foreach (AnimationRun run in _active.Values)
            Restore(run);
        _active.Clear();
        _completedThisTick.Clear();
    }
}
