using System;
using System.Globalization;
using System.Linq;

namespace navigationshurely.profiling;

/// <summary>
/// Persistable description of a user-authored visual. Rendering is handled by
/// the Views layer; this class deliberately contains no Avalonia control state.
/// </summary>
public sealed class DesignElement : Data
{
    private DesignKind _kind;
    private double _left = 120, _top = 120, _width = 240, _height = 100;
    private double _fontSize = 24, _opacity = 1, _borderThickness = 1, _cornerRadius;
    private double _shadowBlur, _shadowDepth = 2, _value = 50;
    private int _zIndex = 10;
    private string _text;
    private string _foreground = "#FFFFFFFF", _background = "#00000000";
    private string _border = "#FFFFFFFF", _shadowColor = "#99000000", _imagePath = string.Empty;
    private bool _includeInBackgroundCycle;

    public DesignKind Kind { get => _kind; set => _kind = value; }
    public double Left { get => _left; set => _left = Bounded(value, nameof(Left), -100000, 100000); }
    public double Top { get => _top; set => _top = Bounded(value, nameof(Top), -100000, 100000); }
    public double Width { get => _width; set => _width = Bounded(value, nameof(Width), 1, 20000); }
    public double Height { get => _height; set => _height = Bounded(value, nameof(Height), 1, 20000); }
    public double FontSize { get => _fontSize; set => _fontSize = Bounded(value, nameof(FontSize), 1, 500); }
    public double Opacity { get => _opacity; set => _opacity = Bounded(value, nameof(Opacity), 0, 1); }
    public double BorderThickness { get => _borderThickness; set => _borderThickness = Bounded(value, nameof(BorderThickness), 0, 100); }
    public double CornerRadius { get => _cornerRadius; set => _cornerRadius = Bounded(value, nameof(CornerRadius), 0, 500); }
    public double ShadowBlur { get => _shadowBlur; set => _shadowBlur = Bounded(value, nameof(ShadowBlur), 0, 250); }
    public double ShadowDepth { get => _shadowDepth; set => _shadowDepth = Bounded(value, nameof(ShadowDepth), 0, 250); }
    public int ZIndex
    {
        get => _zIndex;
        set => _zIndex = value is >= -1000 and <= 999 ? value : throw new ArgumentOutOfRangeException(nameof(ZIndex), "ZIndex must be between -1000 and 999; 1000 is reserved for the layout editor.");
    }
    public double Value { get => _value; set => _value = Bounded(value, nameof(Value), 0, 100); }
    public string Text { get => _text; set => _text = value ?? string.Empty; }
    public string Foreground { get => _foreground; set => _foreground = ValidateColourToken(value, nameof(Foreground)); }
    public string Background { get => _background; set => _background = ValidateColourToken(value, nameof(Background)); }
    public string Border { get => _border; set => _border = ValidateColourToken(value, nameof(Border)); }
    public string ShadowColor { get => _shadowColor; set => _shadowColor = ValidateColourToken(value, nameof(ShadowColor)); }
    public string ImagePath { get => _imagePath; set => _imagePath = value ?? string.Empty; }
    public bool IncludeInBackgroundCycle { get => _includeInBackgroundCycle; set => _includeInBackgroundCycle = value; }

    public DesignElement(string name, DesignKind kind) : base(name)
    {
        _kind = kind;
        _text = name;
        if (kind == DesignKind.Circle) _height = _width;
        if (kind == DesignKind.Image) { _width = 400; _height = 250; _text = string.Empty; }
        if (kind == DesignKind.ScrollView) _text = "A scrollable text area. Use design set to change this content.";
    }

    public override string Info =>
        $"Type={Kind}\nLeft={Left}\nTop={Top}\nWidth={Width}\nHeight={Height}\nZIndex={ZIndex}\n" +
        $"Text={Text}\nForeground={Foreground}\nBackground={Background}\nBorder={Border}\n" +
        $"BorderThickness={BorderThickness}\nCornerRadius={CornerRadius}\nFontSize={FontSize}\n" +
        $"Opacity={Opacity}\nShadowColor={ShadowColor}\nShadowBlur={ShadowBlur}\nShadowDepth={ShadowDepth}\n" +
        $"ImagePath={ImagePath}\nIncludeInBackgroundCycle={IncludeInBackgroundCycle}\nValue={Value}";

    public DesignElement Clone(string newName) => new(newName, Kind)
    {
        Left = Math.Min(Left + 24, 100000), Top = Math.Min(Top + 24, 100000),
        Width = Width, Height = Height, FontSize = FontSize, Opacity = Opacity,
        BorderThickness = BorderThickness, CornerRadius = CornerRadius,
        ShadowBlur = ShadowBlur, ShadowDepth = ShadowDepth, ZIndex = Math.Min(ZIndex + 1, 999),
        Value = Value, Text = Text, Foreground = Foreground, Background = Background,
        Border = Border, ShadowColor = ShadowColor, ImagePath = ImagePath,
        IncludeInBackgroundCycle = IncludeInBackgroundCycle
    };

    public DesignElementSnapshot ToSnapshot() => new()
    {
        Kind = Kind.ToString(), Left = Left, Top = Top, Width = Width, Height = Height,
        FontSize = FontSize, Opacity = Opacity, BorderThickness = BorderThickness,
        CornerRadius = CornerRadius, ShadowBlur = ShadowBlur, ShadowDepth = ShadowDepth,
        ZIndex = ZIndex, Value = Value, Text = Text, Foreground = Foreground,
        Background = Background, Border = Border, ShadowColor = ShadowColor,
        ImagePath = ImagePath, IncludeInBackgroundCycle = IncludeInBackgroundCycle
    };

    public static DesignElement FromSnapshot(string name, DesignElementSnapshot snapshot)
    {
        if (!Enum.TryParse(snapshot.Kind, true, out DesignKind kind) || !Enum.IsDefined(typeof(DesignKind), kind))
            throw new InvalidOperationException($"Unknown design type '{snapshot.Kind}'.");
        return new DesignElement(name, kind)
        {
            Left = snapshot.Left, Top = snapshot.Top, Width = snapshot.Width, Height = snapshot.Height,
            FontSize = snapshot.FontSize, Opacity = snapshot.Opacity, BorderThickness = snapshot.BorderThickness,
            CornerRadius = snapshot.CornerRadius, ShadowBlur = snapshot.ShadowBlur, ShadowDepth = snapshot.ShadowDepth,
            ZIndex = snapshot.ZIndex, Value = snapshot.Value, Text = snapshot.Text ?? string.Empty,
            Foreground = snapshot.Foreground ?? "#FFFFFFFF", Background = snapshot.Background ?? "#00000000",
            Border = snapshot.Border ?? "#FFFFFFFF", ShadowColor = snapshot.ShadowColor ?? "#99000000",
            ImagePath = snapshot.ImagePath ?? string.Empty, IncludeInBackgroundCycle = snapshot.IncludeInBackgroundCycle
        };
    }

    private static double Bounded(double value, string property, double min, double max)
    {
        if (!double.IsFinite(value) || value < min || value > max)
            throw new ArgumentOutOfRangeException(property, $"{property} must be between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}.");
        return value;
    }

    private static string ValidateColourToken(string? value, string property)
    {
        string candidate = value?.Trim() ?? string.Empty;
        if (candidate.Length == 0) throw new ArgumentException($"{property} cannot be empty.");
        string token = candidate.ToLowerInvariant();
        if (token is "accent" or "profile-accent" or "theme-accent" or "profile-foreground" or "theme-foreground" or
            "profile-background" or "theme-background" or "profile-border" or "theme-border") return candidate;
        if (candidate.Length is 7 or 9 && candidate[0] == '#' && candidate.AsSpan(1).ToString().All(Uri.IsHexDigit))
            return candidate;
        if (Enum.TryParse(candidate, true, out System.Drawing.KnownColor namedColour) && Enum.IsDefined(namedColour))
            return candidate;
        throw new FormatException($"'{candidate}' is not a valid colour or profile colour token.");
    }
}
