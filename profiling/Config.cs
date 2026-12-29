using System;
using System.Globalization;
using System.Linq;

namespace navigationshurely.profiling;

/// <summary>Portable, serialisable configuration for one visual surface.</summary>
public sealed class Config : Data
{
    private const double DefaultRightOffset = 40;
    public UserInterface Identifier { get; }
    public double Top { get; set; }
    public double Left { get; set; }
    // NaN means left-anchored (the legacy/default behaviour). A finite Right
    // value anchors the control to the canvas's right edge instead.
    public double Right { get; set; } = double.NaN;
    public double Width { get; set; } = double.NaN;
    public double Height { get; set; } = double.NaN;
    public double FontSize { get; set; } = 12;
    public double ContentScale { get; set; } = 1;
    public bool IsVisible { get; set; } = true;
    public string TextAlignment { get; set; } = "Left";
    public string Foreground { get; set; } = "#FFFFFFFF";
    public string Background { get; set; } = "#00000000";
    public string BorderBrush { get; set; } = "#00000000";
    public string Accent { get; set; } = "#FFFFFFFF";
    public int Size { get; set; }

    // These are the only controls whose horizontal position is anchored to the
    // right edge of the canvas. All other controls remain left-anchored.
    private static bool UsesRightAnchor(UserInterface id) =>
        id is UserInterface.ModeBox or UserInterface.BufferBox;

    public Config(UserInterface id) : base(id.ToString())
    {
        Identifier = id;
        _title = id + ".config";
        SetDefaults(id);
    }

    public override void Rename(string name) => SetFileName(name);

    public override string Info => string.Join("\n", new[]
    {
        $"Control={Identifier}", $"Top={Format(Top)}", $"Left={Format(Left)}",
        $"Right={FormatOffset(Right)}", $"Width={FormatDimension(Width)}", $"Height={FormatDimension(Height)}",
        $"FontSize={Format(FontSize)}", $"ContentScale={Format(ContentScale)}",
        $"Visibility={(IsVisible ? "Visible" : "Collapsed")}", $"TextAlignment={TextAlignment}",
        $"Foreground={Foreground}", $"Background={Background}", $"BorderBrush={BorderBrush}",
        $"Accent={Accent}", $"Size={Size}"
    });

    public void SetPosition(double? left, double? top)
    {
        if (!left.HasValue && !top.HasValue) throw new ArgumentException("At least one coordinate must be supplied.");
        if (left.HasValue && !double.IsFinite(left.Value)) throw new ArgumentOutOfRangeException(nameof(left));
        if (top.HasValue && !double.IsFinite(top.Value)) throw new ArgumentOutOfRangeException(nameof(top));

        // ModeBox and BufferBox are permanently right-anchored. Accepting a
        // left coordinate here would silently switch them back to left anchoring,
        // which makes a width increase grow toward the right. Use relative
        // 'shift' for movement, or edit their Right offset in the profile config.
        if (left.HasValue && UsesRightAnchor(Identifier))
            throw new InvalidOperationException($"{Identifier} is right-anchored. Use 'shift' to move it, or edit its Right offset.");

        if (left.HasValue) Left = left.Value;
        if (top.HasValue) Top = top.Value;
    }

    public void ShiftPosition(double? deltaX, double? deltaY)
    {
        if (!deltaX.HasValue && !deltaY.HasValue)
            throw new ArgumentException("At least one coordinate shift must be supplied.");
        if (deltaX.HasValue && !double.IsFinite(deltaX.Value))
            throw new ArgumentOutOfRangeException(nameof(deltaX));
        if (deltaY.HasValue && !double.IsFinite(deltaY.Value))
            throw new ArgumentOutOfRangeException(nameof(deltaY));

        double nextLeft = Left;
        double nextRight = UsesRightAnchor(Identifier)
            ? (double.IsFinite(Right) ? Right : DefaultRightOffset)
            : double.NaN;
        double nextTop = Top;
        if (deltaX.HasValue)
        {
            if (UsesRightAnchor(Identifier))
                nextRight -= deltaX.Value;
            else
                nextLeft += deltaX.Value;
        }
        if (deltaY.HasValue)
            nextTop += deltaY.Value;

        if (!double.IsFinite(nextLeft) || !double.IsFinite(nextTop) ||
            (!double.IsNaN(nextRight) && !double.IsFinite(nextRight)))
            throw new ArgumentOutOfRangeException("Position shift produced an invalid coordinate.");

        Left = nextLeft;
        Right = nextRight;
        Top = nextTop;
    }

    public void SetLayout(
        double left,
        double top,
        double width,
        double height,
        double? fontSize = null,
        double? contentScale = null,
        double? right = null)
    {
        if (!double.IsFinite(left) || !double.IsFinite(top))
            throw new ArgumentOutOfRangeException("Position must be finite.");
        if ((!double.IsNaN(width) && (!double.IsFinite(width) || width < 0)) ||
            (!double.IsNaN(height) && (!double.IsFinite(height) || height < 0)))
            throw new ArgumentOutOfRangeException("Dimensions must be finite, non-negative, or Auto (NaN).");
        if (fontSize.HasValue && (!double.IsFinite(fontSize.Value) || fontSize.Value <= 0))
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (contentScale.HasValue && (!double.IsFinite(contentScale.Value) || contentScale.Value <= 0))
            throw new ArgumentOutOfRangeException(nameof(contentScale));

        if (right.HasValue && !double.IsFinite(right.Value))
            throw new ArgumentOutOfRangeException(nameof(right));

        Left = left;
        Top = top;
        if (UsesRightAnchor(Identifier))
        {
            Right = right ?? (double.IsFinite(Right) ? Right : DefaultRightOffset);
        }
        else
        {
            Right = double.NaN;
        }
        Width = width;
        Height = height;
        if (fontSize.HasValue) FontSize = fontSize.Value;
        if (contentScale.HasValue) ContentScale = contentScale.Value;
    }

    public void SetColours(string? foreground, string? background, string? border, string? accent)
    {
        ValidateColour(foreground, nameof(foreground));
        ValidateColour(background, nameof(background));
        ValidateColour(border, nameof(border));
        ValidateColour(accent, nameof(accent));
        if (foreground != null) Foreground = foreground;
        if (background != null) Background = background;
        if (border != null) BorderBrush = border;
        if (accent != null) Accent = accent;
    }

    /// <summary>Parses a .config text file atomically; invalid input changes nothing.</summary>
    public void ChangeInfo(string info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var values = info.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .Select(line => line.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0].Trim(), parts => parts[1].Trim(), StringComparer.OrdinalIgnoreCase);

        double top = ReadDouble(values, "Top", Top);
        double left = ReadDouble(values, "Left", Left);
        // ModeBox and BufferBox are always right-anchored. An absent or legacy
        // "Right=Auto" value falls back to their current/default right offset.
        // Every other control remains left-anchored regardless of file contents.
        double right = double.NaN;
        if (UsesRightAnchor(Identifier))
        {
            right = ReadOffset(values, "Right", Right);
            if (!double.IsFinite(right))
                right = double.IsFinite(Right) ? Right : DefaultRightOffset;
        }
        double width = ReadDimension(values, "Width", Width);
        double height = ReadDimension(values, "Height", Height);
        double font = ReadDouble(values, "FontSize", FontSize);
        double scale = ReadDouble(values, "ContentScale", ContentScale);
        int size = values.TryGetValue("Size", out string? sizeText) && int.TryParse(sizeText, out int parsedSize) ? parsedSize : Size;
        bool visible = !values.TryGetValue("Visibility", out string? visibility) ||
            !(visibility.Equals("Collapsed", StringComparison.OrdinalIgnoreCase) || visibility.Equals("Hidden", StringComparison.OrdinalIgnoreCase));
        if (!double.IsFinite(top) || !double.IsFinite(left) || (!double.IsNaN(right) && !double.IsFinite(right)) ||
            !double.IsFinite(font) || font <= 0 || !double.IsFinite(scale) || scale <= 0)
            throw new FormatException("Configuration contains an invalid position, font size, or content scale.");
        ValidateDimension(width, "Width"); ValidateDimension(height, "Height");

        string alignment = Read(values, "TextAlignment", TextAlignment);
        if (!new[] { "Left", "Center", "Right", "Justify" }.Contains(alignment, StringComparer.OrdinalIgnoreCase))
            throw new FormatException($"Invalid text alignment '{alignment}'.");
        string foreground = Read(values, "Foreground", Foreground);
        string background = Read(values, "Background", Background);
        string border = Read(values, "BorderBrush", BorderBrush);
        string accent = Read(values, "Accent", Accent);
        ValidateColour(foreground, "Foreground");
        ValidateColour(background, "Background");
        ValidateColour(border, "BorderBrush");
        ValidateColour(accent, "Accent");

        Top = top; Left = left; Right = right; Width = width; Height = height; FontSize = font; ContentScale = scale; Size = size; IsVisible = visible;
        // The mode label shares BufferBox's right edge and therefore must
        // keep its text right-aligned. Normalize older saved profiles too.
        TextAlignment = Identifier == UserInterface.ModeBox ? "Right" : alignment;
        Foreground = foreground;
        Background = background;
        BorderBrush = border;
        Accent = accent;
    }

    private void SetDefaults(UserInterface id)
    {
        switch (id)
        {
            case UserInterface.TitleBox: Left = 96; Top = 90; FontSize = 70; break;
            case UserInterface.TranslationBox: Left = 96; Top = 162; FontSize = 40; Foreground = "#FFEEFF36"; break;
            case UserInterface.FrequencyBox: Left = 1650; Top = 900; Width = 240; FontSize = 17; Foreground = "#FF9FCBDF"; break;
            // AliasBox measures to its text. A fixed 1920px width makes its
            // layout-edit bounds span the full canvas even though the label is short.
            case UserInterface.AliasBox: Left = 100; Top = 1040; Width = double.NaN; FontSize = 17; Foreground = "#FF54C8FF"; break;
            case UserInterface.HintBox: Left = 100; Top = 1010; FontSize = 25; Foreground = "#FFFFFFFF"; break;
            case UserInterface.ModeBox: Right = 40; Top = 940; Width = 300; FontSize = 24; TextAlignment = "Right"; break;
            case UserInterface.VerseBox: Left = 96; Top = 230; Width = 1728; Height = 800; FontSize = 90; TextAlignment = "Center"; break;
            case UserInterface.GuidedHud: Left = 1400; Top = 972; Width = 480; Height = 108; Foreground = "#FF000000"; Background = "#00000000"; BorderBrush = "#FF68788C"; Accent = "#FFE5B94F"; break;
            case UserInterface.RightList: Left = 1830; Top = 173; Width = 90; Height = 700; Foreground = "#FFF1F5F9"; Background = "#00000000"; Accent = "#FFEEFF36"; break;
            case UserInterface.BottomList: Left = 30; Top = 946; Height = 58; Foreground = "#FFF1F5F9"; Background = "#00000000"; Accent = "#FFEEFF36"; break;
            case UserInterface.GuidedSearchBox: Left = 30; Top = 860; Width = 350; Height = 62; FontSize = 18; Foreground = "#FFF3F6FA"; Background = "#D915202B"; BorderBrush = "#806C8798"; Accent = "#FF83AEB5"; break;
            case UserInterface.BufferBox: Right = 40; Top = 980; Foreground = "#FF182126"; BorderBrush = "#20FFFFFF"; Accent = "#FFE5B94F"; break;
            case UserInterface.Terminal: Foreground = "#FFFFFFFF"; Background = "#FF2E2E2E"; BorderBrush = "#FF6B6B6A"; Accent = "#FF54C8FF"; break;
            case UserInterface.EnterBox: Foreground = "#FFFFFFFF"; break;
        }
    }

    private static double ReadDouble(System.Collections.Generic.Dictionary<string,string> values, string key, double fallback) =>
        values.TryGetValue(key, out string? raw) ? ParseDouble(raw, key) : fallback;
    private static double ReadDimension(System.Collections.Generic.Dictionary<string,string> values, string key, double fallback) =>
        values.TryGetValue(key, out string? raw) ? (raw.Equals("Auto", StringComparison.OrdinalIgnoreCase) ? double.NaN : ParseDouble(raw, key)) : fallback;
    private static double ReadOffset(System.Collections.Generic.Dictionary<string,string> values, string key, double fallback) =>
        values.TryGetValue(key, out string? raw) ? (raw.Equals("Auto", StringComparison.OrdinalIgnoreCase) ? double.NaN : ParseDouble(raw, key)) : fallback;
    private static double ParseDouble(string raw, string key) => double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : throw new FormatException($"Invalid {key} value '{raw}'.");
    private static string Read(System.Collections.Generic.Dictionary<string,string> values, string key, string fallback) => values.TryGetValue(key, out string? value) ? value : fallback;
    private static void ValidateDimension(double value, string key) { if (!double.IsNaN(value) && (!double.IsFinite(value) || value < 0)) throw new FormatException($"Invalid {key} value."); }
    private static void ValidateColour(string? value, string property)
    {
        if (value == null) return;
        if (value.Length is not (7 or 9) || value[0] != '#' || !value.AsSpan(1).ToString().All(Uri.IsHexDigit))
            throw new FormatException($"{property} must be #RRGGBB or #AARRGGBB.");
    }
    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string FormatDimension(double value) => double.IsNaN(value) ? "Auto" : Format(value);
    private static string FormatOffset(double value) => double.IsNaN(value) ? "Auto" : Format(value);
}
