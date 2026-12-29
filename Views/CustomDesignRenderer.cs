using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Layout;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using navigationshurely.profiling;

namespace navigationshurely.Views;

/// <summary>
/// Builds native Avalonia controls from profile-owned DesignElement data.
/// It is intentionally view-only: no view/control instances enter persistence
/// or terminal command processing.
/// </summary>
public sealed class CustomDesignRenderer : IDisposable
{
    private readonly Canvas _canvas;
    private readonly Dictionary<string, Control> _rendered = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Control> _renderedRoots = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<DesignElement, Control> _controlsByDesign = new(ReferenceEqualityComparer.Instance);
    private readonly List<(DesignElement Design, Control Control)> _layoutTargets = new();
    private readonly Dictionary<string, Bitmap> _imageCache = new(StringComparer.OrdinalIgnoreCase);
    private IBrush? _profileAccent, _profileForeground, _profileBackground, _profileBorder;
    private bool _disposed;

    public CustomDesignRenderer(Canvas canvas) => _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));

    // Dictionary.ValueCollection is already an IReadOnlyCollection. Returning
    // it avoids allocating a snapshot merely to enumerate animation targets.
    public IReadOnlyCollection<Control> RenderedElements => _rendered.Values;
    /// <summary>Stable model/control pairs rebuilt only when the profile is rendered.</summary>
    public IReadOnlyList<(DesignElement Design, Control Control)> LayoutTargets => _layoutTargets;
    public Control? Find(string name) => _rendered.TryGetValue(name, out Control? found) ? found : null;

    public bool IsCurrent(DesignElement design, Control control) =>
        !_disposed && _controlsByDesign.TryGetValue(design, out Control? current) &&
        ReferenceEquals(current, control) && _renderedRoots.Contains(control) &&
        ReferenceEquals(control.GetVisualParent(), _canvas);

    /// <summary>
    /// Updates only one existing visual. In particular, image controls keep the
    /// same cached Bitmap while being moved or resized.
    /// </summary>
    public void ApplyGeometry(DesignElement design)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_controlsByDesign.TryGetValue(design, out Control? visual))
            return;

        ApplyGeometryToVisual(design, visual);
    }

    public bool IsWithinCustomDesign(Visual? candidate)
    {
        while (candidate is not null)
        {
            if (candidate is Control control && _renderedRoots.Contains(control))
                return true;
            candidate = candidate.GetVisualParent();
        }
        return false;
    }

    public void Refresh(IEnumerable<DesignElement> designs, Config theme)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(designs);
        ArgumentNullException.ThrowIfNull(theme);

        _profileAccent = SafeBrush(theme.Accent);
        _profileForeground = SafeBrush(theme.Foreground);
        _profileBackground = SafeBrush(theme.Background);
        _profileBorder = SafeBrush(theme.BorderBrush);

        foreach (Control previous in _rendered.Values)
            _canvas.Children.Remove(previous);
        _rendered.Clear();
        _renderedRoots.Clear();
        _controlsByDesign.Clear();
        _layoutTargets.Clear();
        foreach (Bitmap cached in _imageCache.Values) cached.Dispose();
        _imageCache.Clear();

        foreach (DesignElement design in designs.OrderBy(item => item.ZIndex))
        {
            try
            {
                Control visual = CreateVisual(design);
                ApplyGeometryToVisual(design, visual);
                visual.Opacity = design.Opacity;
                visual.ZIndex = design.ZIndex;
                visual.UseLayoutRounding = true;
                _canvas.Children.Add(visual);

                // Match the dictionary's last-entry-wins behaviour for
                // duplicate names, including hit-test membership.
                if (_rendered.TryGetValue(design.Name, out Control? previous))
                    _renderedRoots.Remove(previous);
                _rendered[design.Name] = visual;
                _renderedRoots.Add(visual);
                _controlsByDesign[design] = visual;
                _layoutTargets.Add((design, visual));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Could not render custom design '{design.Name}': {ex}");
            }
        }
    }

    private static void ApplyGeometryToVisual(DesignElement design, Control visual)
    {
        visual.Width = design.Width;
        visual.Height = design.Height;
        Canvas.SetLeft(visual, design.Left);
        Canvas.SetTop(visual, design.Top);

        if (design.Kind == DesignKind.Triangle && visual is Polygon triangle && triangle.Points.Count >= 3)
        {
            // Update the existing point collection in place: resize events do
            // not allocate replacement geometry on every pointer movement.
            triangle.Points[0] = new Point(design.Width / 2, 0);
            triangle.Points[1] = new Point(design.Width, design.Height);
            triangle.Points[2] = new Point(0, design.Height);
        }
        else if (design.Kind == DesignKind.Diamond && visual is Polygon diamond && diamond.Points.Count >= 4)
        {
            diamond.Points[0] = new Point(design.Width / 2, 0);
            diamond.Points[1] = new Point(design.Width, design.Height / 2);
            diamond.Points[2] = new Point(design.Width / 2, design.Height);
            diamond.Points[3] = new Point(0, design.Height / 2);
        }
        else if (design.Kind == DesignKind.Line && visual is Border hitTarget && hitTarget.Child is Line line)
        {
            // Keep a minimum 10-unit hit strip around the actual line. The root
            // bounds are widened only for hit testing; the outline uses model bounds.
            double hitWidth = Math.Max(10, design.Width);
            double hitHeight = Math.Max(10, design.Height);
            double horizontalPadding = (hitWidth - design.Width) / 2;
            double verticalPadding = (hitHeight - design.Height) / 2;
            hitTarget.Width = hitWidth;
            hitTarget.Height = hitHeight;
            line.Width = design.Width;
            line.Height = design.Height;
            line.Margin = new Thickness(horizontalPadding, verticalPadding, 0, 0);
            line.HorizontalAlignment = HorizontalAlignment.Left;
            line.VerticalAlignment = VerticalAlignment.Top;
            line.StartPoint = new Point(0, 0);
            line.EndPoint = new Point(design.Width, design.Height);
            Canvas.SetLeft(hitTarget, design.Left - horizontalPadding);
            Canvas.SetTop(hitTarget, design.Top - verticalPadding);
        }
    }

    private Control CreateVisual(DesignElement design)
    {
        IBrush foreground = MakeBrush(design.Foreground);
        IBrush background = MakeBrush(design.Background);
        IBrush border = MakeBrush(design.Border);
        var radius = new CornerRadius(design.CornerRadius);
        Control visual;

        switch (design.Kind)
        {
            case DesignKind.Rectangle:
                visual = new Border { Background = background, BorderBrush = border,
                    BorderThickness = new Thickness(design.BorderThickness), CornerRadius = radius,
                    Child = MakeText(design, foreground) };
                break;

            case DesignKind.Circle:
                visual = new Ellipse { Fill = background, Stroke = border, StrokeThickness = design.BorderThickness };
                break;

            case DesignKind.Triangle:
                visual = MakePolygon(new[] { new Point(design.Width / 2, 0), new Point(design.Width, design.Height), new Point(0, design.Height) }, background, border, design.BorderThickness);
                break;

            case DesignKind.Diamond:
                visual = MakePolygon(new[] { new Point(design.Width / 2, 0), new Point(design.Width, design.Height / 2), new Point(design.Width / 2, design.Height), new Point(0, design.Height / 2) }, background, border, design.BorderThickness);
                break;

            case DesignKind.Line:
                // The transparent Border gives thin/diagonal lines a forgiving
                // rectangular hit target without thickening their visible stroke.
                visual = new Border { Background = Brushes.Transparent,
                    Child = new Line { StartPoint = new Point(0, 0), EndPoint = new Point(design.Width, design.Height),
                        Stroke = border, StrokeThickness = Math.Max(1, design.BorderThickness) } };
                break;

            case DesignKind.Text:
                visual = new Border { Background = background, BorderBrush = border,
                    BorderThickness = new Thickness(design.BorderThickness), CornerRadius = radius,
                    Child = new TextBlock { Text = design.Text, Foreground = foreground,
                        FontSize = design.FontSize, TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4) } };
                break;

            case DesignKind.Border:
                visual = new Border { Background = background, BorderBrush = border,
                    BorderThickness = new Thickness(design.BorderThickness), CornerRadius = radius,
                    Padding = new Thickness(8), Child = MakeText(design, foreground) };
                break;

            case DesignKind.ScrollView:
                visual = new Border { Background = background, BorderBrush = border,
                    BorderThickness = new Thickness(design.BorderThickness), CornerRadius = radius,
                    ClipToBounds = true, Child = new ScrollViewer { Content = new TextBlock {
                        Text = design.Text, Foreground = foreground, FontSize = design.FontSize,
                        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) } } };
                break;

            case DesignKind.Image:
                visual = CreateImage(design, background, border, radius);
                break;

            case DesignKind.Button:
                visual = new Button { Content = design.Text, Foreground = foreground, Background = background,
                    BorderBrush = border, BorderThickness = new Thickness(design.BorderThickness),
                    FontSize = design.FontSize, Padding = new Thickness(8), HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center };
                break;

            case DesignKind.TextBox:
                visual = new TextBox { Text = design.Text, Foreground = foreground, Background = background,
                    BorderBrush = border, BorderThickness = new Thickness(design.BorderThickness),
                    FontSize = design.FontSize, Padding = new Thickness(6), TextWrapping = TextWrapping.Wrap,
                    AcceptsReturn = true };
                break;

            case DesignKind.CheckBox:
                visual = new CheckBox { Content = design.Text, Foreground = foreground, Background = background,
                    FontSize = design.FontSize, VerticalContentAlignment = VerticalAlignment.Center };
                break;

            case DesignKind.RadioButton:
                visual = new RadioButton { Content = design.Text, Foreground = foreground, Background = background,
                    FontSize = design.FontSize, VerticalContentAlignment = VerticalAlignment.Center };
                break;

            case DesignKind.Label:
                visual = new Label { Content = design.Text, Foreground = foreground, Background = background,
                    FontSize = design.FontSize, Padding = new Thickness(4), VerticalContentAlignment = VerticalAlignment.Center };
                break;

            case DesignKind.ListBox:
                visual = new ListBox { ItemsSource = ParseItems(design.Text), Foreground = foreground,
                    Background = background, BorderBrush = border, BorderThickness = new Thickness(design.BorderThickness),
                    FontSize = design.FontSize };
                break;

            case DesignKind.ComboBox:
                var combo = new ComboBox { ItemsSource = ParseItems(design.Text), Foreground = foreground,
                    Background = background, BorderBrush = border, BorderThickness = new Thickness(design.BorderThickness),
                    FontSize = design.FontSize };
                if (ParseItems(design.Text).Length > 0) combo.SelectedIndex = 0;
                visual = combo;
                break;

            case DesignKind.GroupBox:
                visual = new GroupBox { Header = design.Name, Foreground = foreground, Background = background,
                    BorderBrush = border, FontSize = design.FontSize,
                    Content = new TextBlock { Text = design.Text, Foreground = foreground, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) } };
                break;

            case DesignKind.ProgressBar:
                visual = new ProgressBar { Minimum = 0, Maximum = 100, Value = design.Value, Foreground = foreground, Background = background };
                break;

            case DesignKind.Slider:
                visual = new Slider { Minimum = 0, Maximum = 100, Value = design.Value, Foreground = foreground, Background = background };
                break;

            case DesignKind.Panel:
                visual = new Border { Background = background, BorderBrush = border,
                    BorderThickness = new Thickness(design.BorderThickness), CornerRadius = radius, Padding = new Thickness(8),
                    Child = new StackPanel { Children = { MakeText(design, foreground) } } };
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(design.Kind), design.Kind, "Unsupported custom design kind.");
        }

        if (design.ShadowBlur > 0)
        {
            try
            {
                visual.Effect = new DropShadowEffect
                {
                    Color = MakeColor(design.ShadowColor),
                    BlurRadius = design.ShadowBlur,
                    OffsetX = design.ShadowDepth,
                    OffsetY = design.ShadowDepth,
                    Opacity = 0.85
                };
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Invalid shadow for '{design.Name}': {ex.Message}"); }
        }
        return visual;
    }

    private static Polygon MakePolygon(IEnumerable<Point> points, IBrush fill, IBrush stroke, double thickness)
    {
        return new Polygon
        {
            // Avalonia Points observes item changes; FreeMove can update the
            // vertices in place without rebuilding the collection per frame.
            Points = new Points(points),
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = thickness
        };
    }

    private Control CreateImage(DesignElement design, IBrush background, IBrush border, CornerRadius radius)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(design.ImagePath) || !File.Exists(design.ImagePath))
                throw new FileNotFoundException("The imported image is missing.", design.ImagePath);
            string fullPath = System.IO.Path.GetFullPath(design.ImagePath);
            if (!_imageCache.TryGetValue(fullPath, out Bitmap? bitmap))
            {
                bitmap = new Bitmap(fullPath);
                _imageCache.Add(fullPath, bitmap);
            }
            return new Border { Background = background, BorderBrush = border,
                BorderThickness = new Thickness(design.BorderThickness), CornerRadius = radius,
                ClipToBounds = true, Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill } };
        }
        catch
        {
            return new Border { Background = background, BorderBrush = border,
                BorderThickness = new Thickness(design.BorderThickness), CornerRadius = radius,
                Child = new TextBlock { Text = $"Unable to load image\n{design.Name}", Foreground = MakeBrush(design.Foreground),
                    TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        }
    }

    private static TextBlock MakeText(DesignElement design, IBrush foreground) => new()
    {
        Text = design.Text, Foreground = foreground, FontSize = design.FontSize,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center,
        Margin = new Thickness(8)
    };

    private static string[] ParseItems(string value) => value
        .Split(new[] { '|', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private IBrush MakeBrush(string value)
    {
        string key = value.Trim().ToLowerInvariant();
        return key switch
        {
            "accent" or "profile-accent" or "theme-accent" => _profileAccent ?? Brushes.White,
            "profile-foreground" or "theme-foreground" => _profileForeground ?? Brushes.White,
            "profile-background" or "theme-background" => _profileBackground ?? Brushes.Transparent,
            "profile-border" or "theme-border" => _profileBorder ?? Brushes.Transparent,
            _ => SafeBrush(value) ?? Brushes.Transparent
        };
    }

    private Color MakeColor(string value)
    {
        IBrush brush = MakeBrush(value);
        return brush is ISolidColorBrush solid ? solid.Color : Colors.Black;
    }

    private static IBrush? SafeBrush(string value)
    {
        try { return Brush.Parse(value); }
        catch { return null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (Control visual in _rendered.Values) _canvas.Children.Remove(visual);
        _rendered.Clear();
        _renderedRoots.Clear();
        _controlsByDesign.Clear();
        _layoutTargets.Clear();
        foreach (Bitmap image in _imageCache.Values) image.Dispose();
        _imageCache.Clear();
    }
}
