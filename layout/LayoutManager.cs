using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using navigationshurely.profiling;

namespace navigationshurely.layout;

/// <summary>
/// Avalonia view-side adapter for the profile geometry. It owns pointer capture
/// and the selection overlay; it does not execute shell commands or persist data.
/// </summary>
public sealed class LayoutManager
{
    private const double HandleSize = 12;
    private const double FontScaleMinimum = 0.35;
    private const double FontScaleMaximum = 4.0;

    private readonly Canvas _canvas;
    private readonly IReadOnlyDictionary<UserInterface, Control> _surfaces;
    private readonly IReadOnlyDictionary<ResizeHandle, Border> _handles;
    private readonly Func<UserInterface, Config> _getConfig;
    private readonly Action _save;
    private readonly Action<bool> _setEditingVisibility;
    private readonly Action<double, double> _setVerseDimensions;
    private readonly Border _outline;
    private readonly TextBlock _status;
    private readonly Control? _guidedHudEditSurface;
    private readonly Dictionary<TextBlock, IBrush?> _textBackgrounds = new();
    private readonly Dictionary<Control, IBrush?> _controlBackgrounds = new();

    private DragSession? _drag;
    private IPointer? _capturedPointer;
    private UserInterface? _selected;

    public bool IsEnabled { get; private set; }
    public UserInterface? SelectedControl => _selected;

    public LayoutManager(
        Canvas canvas,
        IReadOnlyDictionary<UserInterface, Control> surfaces,
        IReadOnlyDictionary<ResizeHandle, Border> handles,
        Func<UserInterface, Config> getConfig,
        Border outline,
        TextBlock status,
        Action save,
        Action<bool> setEditingVisibility,
        Action<double, double> setVerseDimensions,
        Control? guidedHudEditSurface = null)
    {
        _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
        _surfaces = surfaces ?? throw new ArgumentNullException(nameof(surfaces));
        _handles = handles ?? throw new ArgumentNullException(nameof(handles));
        _getConfig = getConfig ?? throw new ArgumentNullException(nameof(getConfig));
        _outline = outline ?? throw new ArgumentNullException(nameof(outline));
        _status = status ?? throw new ArgumentNullException(nameof(status));
        _save = save ?? throw new ArgumentNullException(nameof(save));
        _setEditingVisibility = setEditingVisibility ?? throw new ArgumentNullException(nameof(setEditingVisibility));
        _setVerseDimensions = setVerseDimensions ?? throw new ArgumentNullException(nameof(setVerseDimensions));
        _guidedHudEditSurface = guidedHudEditSurface;

        foreach (KeyValuePair<UserInterface, Control> pair in _surfaces)
            pair.Value.AddHandler(InputElement.PointerPressedEvent, Surface_PointerPressed,
                RoutingStrategies.Tunnel, handledEventsToo: true);

        foreach (KeyValuePair<ResizeHandle, Border> pair in _handles)
            pair.Value.AddHandler(InputElement.PointerPressedEvent, Handle_PointerPressed,
                RoutingStrategies.Tunnel, handledEventsToo: true);

        // Captured pointer events are delivered to the canvas even after the
        // cursor leaves the original region or moves over an adjacent surface.
        _canvas.PointerMoved += Canvas_PointerMoved;
        _canvas.PointerReleased += Canvas_PointerReleased;
    }

    public void ApplyProfile()
    {
        foreach (KeyValuePair<UserInterface, Control> pair in _surfaces)
            Apply(pair.Key, pair.Value, _getConfig(pair.Key));
        UpdateSelectionOverlay();
    }

    public void SetEditMode(bool enabled)
    {
        if (IsEnabled == enabled) return;
        IsEnabled = enabled;
        CancelDrag();
        _setEditingVisibility(enabled);

        _status.IsVisible = enabled;
        _status.Text = enabled
            ? "LAYOUT EDIT  |  Select a region to move or resize  |  Shift: free corner resize  |  Esc: exit"
            : string.Empty;

        foreach (Control control in _surfaces.Values)
        {
            if (control is TextBlock text)
            {
                if (enabled)
                {
                    _textBackgrounds.TryAdd(text, text.Background);
                    text.Background = Brushes.Transparent;
                }
                else if (_textBackgrounds.Remove(text, out IBrush? background))
                {
                    text.Background = background;
                }
            }
            else if (control is Border border)
            {
                if (enabled)
                {
                    _controlBackgrounds.TryAdd(border, border.Background);
                    if (border.Background is null) border.Background = Brushes.Transparent;
                }
                else if (_controlBackgrounds.Remove(border, out IBrush? background))
                {
                    border.Background = background;
                }
            }
        }

        if (_guidedHudEditSurface != null)
            _guidedHudEditSurface.IsVisible = enabled;

        if (!enabled)
        {
            _selected = null;
            _outline.IsVisible = false;
            foreach (Border handle in _handles.Values) handle.IsVisible = false;
            _save();
        }
        else
        {
            _canvas.Focus();
            UpdateSelectionOverlay();
        }
    }

    public void RefreshProfile() => ApplyProfile();

    private void Surface_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsEnabled || sender is not Control control)
            return;

        var properties = e.GetCurrentPoint(_canvas).Properties;
        if (properties.IsRightButtonPressed)
        {
            e.Handled = true;
            return;
        }
        if (!properties.IsLeftButtonPressed) return;

        UserInterface? id = FindSurface(control);
        if (!id.HasValue) return;
        BeginDrag(id.Value, null, e.GetPosition(_canvas), e.Pointer);
        e.Handled = true;
    }

    private void Handle_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsEnabled || sender is not Border border) return;
        var properties = e.GetCurrentPoint(_canvas).Properties;
        if (properties.IsRightButtonPressed)
        {
            e.Handled = true;
            return;
        }
        if (!properties.IsLeftButtonPressed || !_selected.HasValue) return;

        foreach (KeyValuePair<ResizeHandle, Border> pair in _handles)
        {
            if (!ReferenceEquals(pair.Value, border)) continue;
            BeginDrag(_selected.Value, pair.Key, e.GetPosition(_canvas), e.Pointer);
            e.Handled = true;
            return;
        }
    }

    private void Canvas_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!IsEnabled || _drag == null || !e.GetCurrentPoint(_canvas).Properties.IsLeftButtonPressed)
            return;

        DragSession session = _drag;
        if (!ReferenceEquals(session.StartConfig, _getConfig(session.Control)))
        {
            CancelDrag();
            UpdateSelectionOverlay();
            e.Handled = true;
            return;
        }

        Point now = e.GetPosition(_canvas);
        double dx = now.X - session.StartPoint.X;
        double dy = now.Y - session.StartPoint.Y;

        if (session.Handle.HasValue)
        {
            bool preserveAspect = LayoutGeometry.IsCorner(session.Handle.Value) &&
                (session.Control == UserInterface.TitleBox || (e.KeyModifiers & KeyModifiers.Shift) == 0);
            (double minWidth, double minHeight) = MinimumSize(session.Control);
            LayoutBounds resized = LayoutGeometry.Resize(session.StartBounds, session.Handle.Value,
                dx, dy, preserveAspect, minWidth, minHeight, _canvas.Width, _canvas.Height);
            ApplyResize(session, resized);
        }
        else
        {
            LayoutBounds moved = LayoutGeometry.Move(session.StartBounds, dx, dy, _canvas.Width, _canvas.Height);
            bool naturalSize = session.Control is UserInterface.TitleBox or UserInterface.AliasBox;
            double width = naturalSize || double.IsNaN(session.StartConfig.Width) ? double.NaN : moved.Width;
            double height = naturalSize || double.IsNaN(session.StartConfig.Height) ? double.NaN : moved.Height;
            session.StartConfig.SetLayout(moved.Left, moved.Top, width, height,
                right: GetRightAnchor(session.Control, session.StartConfig, moved));
        }

        Apply(session.Control, _surfaces[session.Control], session.StartConfig);
        UpdateSelectionOverlay();
        e.Handled = true;
    }

    private void Canvas_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!IsEnabled || _drag == null) return;
        CancelDrag();
        UpdateSelectionOverlay();
        _save();
        e.Handled = true;
    }

    private void BeginDrag(UserInterface control, ResizeHandle? handle, Point startPoint, IPointer pointer)
    {
        _selected = control;
        Config config = _getConfig(control);
        LayoutBounds bounds = GetCurrentBounds(control, config);
        _drag = new DragSession(control, handle, startPoint, bounds, config, config.FontSize, config.ContentScale);
        _capturedPointer = pointer;
        pointer.Capture(_canvas);
        UpdateSelectionOverlay();

        _status.Text = control == UserInterface.TitleBox
            ? $"LAYOUT EDIT  |  {control}  |  Drag body: move  |  Resize: uniform text scaling  |  Esc: exit"
            : $"LAYOUT EDIT  |  {control}  |  Drag body: move  |  Corner: proportional  |  Shift: free resize  |  Esc: exit";
    }

    private void ApplyResize(DragSession session, LayoutBounds bounds)
    {
        double widthScale = bounds.Width / Math.Max(1, session.StartBounds.Width);
        double heightScale = bounds.Height / Math.Max(1, session.StartBounds.Height);
        double scale = Math.Clamp(Math.Sqrt(widthScale * heightScale), FontScaleMinimum, FontScaleMaximum);
        ResizeHandle handle = session.Handle!.Value;

        if (session.Control == UserInterface.TitleBox)
        {
            scale = handle switch
            {
                ResizeHandle.East or ResizeHandle.West => widthScale,
                ResizeHandle.North or ResizeHandle.South => heightScale,
                _ => scale
            };
            double fontSize = Math.Clamp(session.StartFontSize * Math.Clamp(scale, FontScaleMinimum, FontScaleMaximum), 6, 240);
            session.StartConfig.SetLayout(bounds.Left, bounds.Top, double.NaN, double.NaN, fontSize: fontSize);
            return;
        }

        if (session.Control == UserInterface.AliasBox)
        {
            // AliasBox remains content-sized even after a layout-editor resize;
            // the gesture changes its font size rather than pinning its width.
            double fontSize = Math.Clamp(session.StartFontSize * scale, 6, 240);
            session.StartConfig.SetLayout(bounds.Left, bounds.Top, double.NaN, double.NaN,
                fontSize: fontSize);
        }
        else if (session.Control is UserInterface.TranslationBox or UserInterface.FrequencyBox or UserInterface.ModeBox)
        {
            double fontSize = Math.Clamp(session.StartFontSize * scale, 6, 240);
            session.StartConfig.SetLayout(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                fontSize: fontSize, right: GetResizeRightAnchor(session));
        }
        else if (session.Control is UserInterface.RightList or UserInterface.BottomList)
        {
            double contentScale = Math.Clamp(session.StartContentScale * scale, 0.35, 4.0);
            session.StartConfig.SetLayout(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                contentScale: contentScale, right: GetResizeRightAnchor(session));
        }
        else
        {
            session.StartConfig.SetLayout(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                right: GetResizeRightAnchor(session));
        }
    }

    private LayoutBounds GetCurrentBounds(UserInterface id, Config config)
    {
        Control control = _surfaces[id];
        bool naturalSize = id is UserInterface.TitleBox or UserInterface.AliasBox;
        double width = naturalSize || double.IsNaN(config.Width) ? ActualDimension(control.Bounds.Width) : config.Width;
        double height = naturalSize || double.IsNaN(config.Height) ? ActualDimension(control.Bounds.Height) : config.Height;

        bool textRegion = control is TextBlock;
        (double minWidth, double minHeight) = MinimumSize(id);
        if (textRegion && width <= 1)
            width = id == UserInterface.AliasBox ? minWidth : Math.Max(minWidth, config.FontSize * 8);
        if (textRegion && height <= 1)
            height = Math.Max(minHeight, config.FontSize * 1.5);

        bool rightAnchored = UsesRightAnchor(id);
        double left = rightAnchored
            ? _canvas.Width - GetRightOffset(config) - width
            : config.Left;
        return LayoutGeometry.Constrain(new LayoutBounds(left, config.Top, Math.Max(1, width), Math.Max(1, height)),
            minWidth, minHeight, _canvas.Width, _canvas.Height);
    }

    private void UpdateSelectionOverlay()
    {
        if (!IsEnabled || !_selected.HasValue || !_surfaces.ContainsKey(_selected.Value))
        {
            _outline.IsVisible = false;
            foreach (Border handle in _handles.Values) handle.IsVisible = false;
            return;
        }

        UserInterface control = _selected.Value;
        Config config = _getConfig(control);
        LayoutBounds bounds = GetCurrentBounds(control, config);
        _outline.IsVisible = true;
        _outline.Width = bounds.Width;
        _outline.Height = bounds.Height;
        Canvas.SetLeft(_outline, bounds.Left);
        Canvas.SetTop(_outline, bounds.Top);

        PlaceHandle(ResizeHandle.NorthWest, bounds.Left, bounds.Top);
        PlaceHandle(ResizeHandle.North, bounds.Left + bounds.Width / 2, bounds.Top);
        PlaceHandle(ResizeHandle.NorthEast, bounds.Right, bounds.Top);
        PlaceHandle(ResizeHandle.East, bounds.Right, bounds.Top + bounds.Height / 2);
        PlaceHandle(ResizeHandle.SouthEast, bounds.Right, bounds.Bottom);
        PlaceHandle(ResizeHandle.South, bounds.Left + bounds.Width / 2, bounds.Bottom);
        PlaceHandle(ResizeHandle.SouthWest, bounds.Left, bounds.Bottom);
        PlaceHandle(ResizeHandle.West, bounds.Left, bounds.Top + bounds.Height / 2);
    }

    private void PlaceHandle(ResizeHandle handle, double x, double y)
    {
        if (!_handles.TryGetValue(handle, out Border? element)) return;
        element.IsVisible = true;
        Canvas.SetLeft(element, x - HandleSize / 2);
        Canvas.SetTop(element, y - HandleSize / 2);
    }

    private static bool UsesRightAnchor(UserInterface id) =>
        id is UserInterface.ModeBox or UserInterface.BufferBox;

    // During resizing, keep the original right offset fixed. Recalculating it
    // from bounds.Right would let the right edge move and make these controls
    // grow to the right. Moving the control body still uses GetRightAnchor().
    private static double GetRightOffset(Config config) =>
        double.IsFinite(config.Right) ? config.Right : 40;

    private static double? GetResizeRightAnchor(DragSession session) =>
        UsesRightAnchor(session.Control)
            ? GetRightOffset(session.StartConfig)
            : null;

    private double? GetRightAnchor(UserInterface id, Config config, LayoutBounds bounds) =>
        UsesRightAnchor(id)
            ? _canvas.Width - bounds.Right
            : null;

    private void Apply(UserInterface id, Control control, Config config)
    {
        if (UsesRightAnchor(id))
        {
            // These two controls never fall back to Canvas.Left. Canvas.Right
            // keeps the right edge fixed as Width changes, so growth is leftward.
            Canvas.SetLeft(control, double.NaN);
            Canvas.SetRight(control, GetRightOffset(config));
        }
        else
        {
            Canvas.SetRight(control, double.NaN);
            Canvas.SetLeft(control, config.Left);
        }
        Canvas.SetTop(control, config.Top);

        if (id is UserInterface.TitleBox or UserInterface.AliasBox)
        {
            // Both labels are sized to their current text. AliasBox must not
            // inherit an old fixed-width config after its alias text changes.
            control.Width = double.NaN;
            control.Height = double.NaN;
        }
        else if (id == UserInterface.VerseBox)
        {
            if (!double.IsNaN(config.Width) && !double.IsNaN(config.Height))
                _setVerseDimensions(config.Width, config.Height);
        }
        else if (id == UserInterface.RightList)
        {
            if (Math.Abs(config.ContentScale - 1) > 0.001)
            {
                // Preserve the existing fixed viewport when a profile has
                // deliberately scaled its ListBox with RenderTransform.
                control.Width = config.Width;
                control.Height = config.Height;
                control.MaxHeight = _canvas.Height;

                if (control is Border scaledRightBorder && scaledRightBorder.Child is Control scaledRightContent)
                    scaledRightContent.MaxHeight = _canvas.Height;
            }
            else
            {
                // The configured height is the list's maximum viewport, not a
                // fixed surface height. Let the Border/ListBox measure to their
                // content while retaining the profile limit for long lists.
                double maxHeight = GetContentLimit(config.Height, _canvas.Height);
                control.Width = config.Width;
                control.Height = double.NaN;
                control.MaxHeight = maxHeight;

                if (control is Border rightBorder && rightBorder.Child is Control rightContent)
                {
                    rightContent.Height = double.NaN;
                    rightContent.MaxHeight = maxHeight;
                }
            }
        }
        else if (id == UserInterface.BottomList)
        {
            if (Math.Abs(config.ContentScale - 1) > 0.001)
            {
                // Keep the old stretched viewport for profiles that use a
                // RenderTransform scale; shrinking it to unscaled content
                // would clip the transformed rows.
                control.Width = config.Width;
                control.Height = config.Height;
                control.MaxWidth = _canvas.Width;

                if (control is Border scaledBottomBorder && scaledBottomBorder.Child is Control scaledBottomContent)
                {
                    scaledBottomContent.MaxWidth = _canvas.Width;
                    scaledBottomContent.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                }
            }
            else
            {
                // The bottom list's configured width is a maximum viewport. Its
                // horizontal ListBox should stay at its natural item width until
                // that limit is reached, then use its existing horizontal scroll.
                double maxWidth = GetContentLimit(config.Width, _canvas.Width);
                control.Width = double.NaN;
                control.Height = config.Height;
                control.MaxWidth = maxWidth;

                if (control is Border bottomBorder && bottomBorder.Child is Control bottomContent)
                {
                    bottomContent.Width = double.NaN;
                    bottomContent.MaxWidth = maxWidth;
                    bottomContent.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
                }
            }
        }
        else
        {
            control.Width = config.Width;
            control.Height = config.Height;
        }

        if ((id is UserInterface.RightList or UserInterface.BottomList) && control is Border listBorder && listBorder.Child is Control listContent)
        {
            listContent.RenderTransform = new ScaleTransform(config.ContentScale, config.ContentScale);
            listContent.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative);
        }

        if (control is TextBlock text)
        {
            // VerseBox font size is owned by the navigation VM (it changes as
            // verses are measured); the other labels use profile FontSize.
            if (id != UserInterface.VerseBox) text.FontSize = config.FontSize;
            text.TextAlignment = ParseAlignment(config.TextAlignment);
            text.Foreground = ParseBrush(config.Foreground, text.Foreground);
            // Background is applied only for the simple text surfaces; complex
            // panels keep their state-bound palette from the MainViewModel.
            if (id is UserInterface.TitleBox or UserInterface.TranslationBox or UserInterface.VerseBox or
                UserInterface.FrequencyBox or UserInterface.AliasBox or UserInterface.ModeBox)
                text.Background = ParseBrush(config.Background, text.Background);
        }
    }

    private static IBrush? ParseBrush(string value, IBrush? fallback)
    {
        try { return Brush.Parse(value); }
        catch { return fallback; }
    }

    private static double ActualDimension(double value) =>
        double.IsFinite(value) && value > 0 ? value : 1;

    private static double GetContentLimit(double configuredLimit, double canvasLimit) =>
        double.IsFinite(configuredLimit) && configuredLimit > 0
            ? configuredLimit
            : canvasLimit;

    private static TextAlignment ParseAlignment(string value) => value.ToLowerInvariant() switch
    {
        "center" => TextAlignment.Center,
        "right" => TextAlignment.Right,
        "justify" => TextAlignment.Justify,
        _ => TextAlignment.Left
    };

    private UserInterface? FindSurface(Control target)
    {
        // Event handlers are attached to the registered surface, so sender is
        // the exact surface even when the original pointer source is a child.
        foreach (KeyValuePair<UserInterface, Control> pair in _surfaces)
            if (ReferenceEquals(pair.Value, target)) return pair.Key;
        if (_guidedHudEditSurface != null && ReferenceEquals(target, _guidedHudEditSurface))
            return UserInterface.GuidedHud;
        return null;
    }

    private static (double Width, double Height) MinimumSize(UserInterface control) => control switch
    {
        UserInterface.TitleBox => (1, 1),
        UserInterface.TranslationBox => (90, 26),
        UserInterface.FrequencyBox => (90, 24),
        // AliasBox is intrinsically sized to its text; a 160px minimum would
        // make the edit outline wider than the actual label.
        UserInterface.AliasBox => (1, 24),
        UserInterface.HintBox => (1, 24),
        UserInterface.ModeBox => (80, 28),
        UserInterface.VerseBox => (240, 120),
        UserInterface.GuidedHud => (120, 36),
        UserInterface.RightList => (85, 180),
        UserInterface.BottomList => (160, 42),
        _ => (40, 30)
    };

    private void CancelDrag()
    {
        _drag = null;
        _capturedPointer?.Capture(null);
        _capturedPointer = null;
    }

    private sealed record DragSession(
        UserInterface Control,
        ResizeHandle? Handle,
        Point StartPoint,
        LayoutBounds StartBounds,
        Config StartConfig,
        double StartFontSize,
        double StartContentScale);
}
