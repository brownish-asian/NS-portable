using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using navigationshurely.profiling;

namespace navigationshurely.layout;

/// <summary>
/// The single FreeMove interaction manager for built-in application surfaces and
/// profile-owned custom designs. Geometry is always expressed in MainCanvas units.
/// </summary>
public sealed class LayoutManager : IDisposable
{
    private const double HandleSize = 12;
    private const double DragThreshold = 4;
    private const double FontScaleMinimum = 0.35;
    private const double FontScaleMaximum = 4.0;
    private const int EditorZIndex = 1000;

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
    private readonly Dictionary<Control, LayoutTarget> _targetsByControl = new(ReferenceEqualityComparer.Instance);
    private readonly List<LayoutTarget> _customTargets = new();

    private DragSession? _session;
    private LayoutTarget? _selected;
    private Func<DesignElement, Control, bool>? _isCustomTargetCurrent;
    private Action<DesignElement>? _applyCustomGeometry;
    private bool _disposed;

    public bool IsEnabled { get; private set; }
    /// <summary>Retains the legacy built-in selection API; custom selections return null.</summary>
    public UserInterface? SelectedControl => _selected?.BuiltInControl;
    public string? SelectedTargetName => _selected?.Name;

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

        // A transparent canvas background makes empty-canvas presses part of the
        // same tunnel route, so they can deselect and cannot leak to the app.
        _canvas.Background ??= Brushes.Transparent;

        foreach (KeyValuePair<UserInterface, Control> pair in _surfaces)
        {
            (double minWidth, double minHeight) = MinimumSize(pair.Key);
            _targetsByControl[pair.Value] = LayoutTarget.BuiltIn(pair.Key, pair.Value, minWidth, minHeight);
        }

        _canvas.AddHandler(InputElement.PointerPressedEvent, Canvas_PointerPressed,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        _canvas.PointerMoved += Canvas_PointerMoved;
        _canvas.AddHandler(InputElement.PointerReleasedEvent, Canvas_PointerReleased,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        _canvas.AddHandler(InputElement.PointerCaptureLostEvent, Canvas_PointerCaptureLost,
            RoutingStrategies.Direct | RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        _canvas.AddHandler(InputElement.PointerWheelChangedEvent, Canvas_PointerWheelChanged,
            RoutingStrategies.Tunnel, handledEventsToo: true);

        _outline.ZIndex = EditorZIndex;
        foreach (Border handle in _handles.Values)
            handle.ZIndex = EditorZIndex;
    }

    public void ApplyProfile()
    {
        // Reapplying a profile while editing must not leave its configured
        // backgrounds visible (or restore an earlier profile's palette later).
        if (IsEnabled) RestoreEditingHitTestBackgrounds();
        foreach (KeyValuePair<UserInterface, Control> pair in _surfaces)
            Apply(pair.Key, pair.Value, _getConfig(pair.Key));
        if (IsEnabled) ApplyEditingHitTestBackgrounds();
        UpdateSelectionOverlay();
    }

    /// <summary>
    /// Replaces the renderer-owned targets after CustomDesignRenderer.Refresh().
    /// This is called only during profile/render refresh, never during a drag.
    /// </summary>
    public void SetCustomDesignTargets(
        IReadOnlyList<(DesignElement Design, Control Control)> targets,
        Func<DesignElement, Control, bool> isCurrent,
        Action<DesignElement> applyGeometry)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(isCurrent);
        ArgumentNullException.ThrowIfNull(applyGeometry);

        ClearCustomDesignTargets();
        _isCustomTargetCurrent = isCurrent;
        _applyCustomGeometry = applyGeometry;

        foreach ((DesignElement design, Control control) in targets)
        {
            (double minWidth, double minHeight) = MinimumSize(design);
            var target = LayoutTarget.CustomDesign(
                design, control, minWidth, minHeight,
                () => _isCustomTargetCurrent?.Invoke(design, control) == true);
            _customTargets.Add(target);
            _targetsByControl[control] = target;
        }

        UpdateSelectionOverlay();
    }

    /// <summary>Invalidates all old-profile targets and any pointer session.</summary>
    public void InvalidateForProfileChange()
    {
        // Keep the already-applied geometry in its owning old Profile. The
        // existing ProfileChanged publisher calls SaveProfiles immediately
        // after its subscribers return, so finalizing here must not write twice.
        FinishInteraction(saveIfChanged: false);
        _selected = null;
        ClearCustomDesignTargets();
        HideSelectionOverlay();
        SetIdleStatus();
    }

    private void ClearCustomDesignTargets()
    {
        if (_session?.Target.IsCustomDesign == true)
            FinishInteraction(saveIfChanged: false);
        if (_selected?.IsCustomDesign == true)
            _selected = null;

        foreach (LayoutTarget target in _customTargets)
            _targetsByControl.Remove(target.Visual);
        _customTargets.Clear();
        UpdateSelectionOverlay();
    }

    public void SetEditMode(bool enabled)
    {
        if (IsEnabled == enabled) return;

        if (!enabled)
        {
            // The regular exit path already saves once. Finalize the active
            // gesture without a second write, then retain the old exit save.
            FinishInteraction(saveIfChanged: false);
        }
        else
        {
            FinishInteraction(saveIfChanged: false);
        }

        IsEnabled = enabled;
        _setEditingVisibility(enabled);
        _status.IsVisible = enabled;
        _status.Text = enabled
            ? "FREEMOVE  |  Select a surface or design  |  Shift: free corner resize  |  Esc: exit"
            : string.Empty;

        if (enabled)
            ApplyEditingHitTestBackgrounds();
        else
            RestoreEditingHitTestBackgrounds();

        if (_guidedHudEditSurface != null)
            _guidedHudEditSurface.IsVisible = enabled;

        if (!enabled)
        {
            _selected = null;
            HideSelectionOverlay();
            _save();
        }
        else
        {
            _canvas.Focus();
            UpdateSelectionOverlay();
        }
    }

    public void RefreshProfile() => ApplyProfile();

    /// <summary>Called by MainWindow when the top-level window loses activation.</summary>
    public void HandleWindowDeactivated()
    {
        if (_session is not null)
            FinishInteraction(saveIfChanged: true);
    }

    private void Canvas_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsEnabled) return;

        // FreeMove owns every pointer button while active. Handling at the
        // canvas tunnel stage prevents Button, TextBox, ListBox, etc. from acting.
        e.Handled = true;
        e.PreventGestureRecognition();

        // One active pointer only. A second touch/stylus/mouse press cannot
        // replace the gesture, even when it lands on another target.
        if (_session is not null)
            return;

        var properties = e.GetCurrentPoint(_canvas).Properties;
        bool onlyLeftButton = properties.IsLeftButtonPressed &&
            !properties.IsRightButtonPressed && !properties.IsMiddleButtonPressed &&
            !properties.IsXButton1Pressed && !properties.IsXButton2Pressed;
        if (!onlyLeftButton)
            return;

        ResizeHandle? handle = FindResizeHandle(e.Source as Visual);
        if (handle.HasValue)
        {
            if (_selected is not null && IsTargetValid(_selected))
                BeginInteraction(_selected, handle, e.GetPosition(_canvas), e.Pointer);
            return;
        }

        LayoutTarget? target = FindTarget(e.Source as Visual);
        if (target is null || !IsTargetValid(target))
        {
            _selected = null;
            HideSelectionOverlay();
            SetIdleStatus();
            return;
        }

        BeginInteraction(target, null, e.GetPosition(_canvas), e.Pointer);
    }

    private void Canvas_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!IsEnabled) return;
        e.Handled = true;
    }

    private void Canvas_PointerMoved(object? sender, PointerEventArgs e)
    {
        DragSession? session = _session;
        if (!IsEnabled || session is null || !ReferenceEquals(e.Pointer, session.Pointer))
            return;

        if (!IsTargetValid(session.Target) ||
            (session.Target.BuiltInControl is UserInterface builtIn &&
             !ReferenceEquals(session.StartConfig, _getConfig(builtIn))))
        {
            FinishInteraction(saveIfChanged: false);
            if (_selected is not null && !IsTargetValid(_selected)) _selected = null;
            UpdateSelectionOverlay();
            e.Handled = true;
            return;
        }

        if (!e.GetCurrentPoint(_canvas).Properties.IsLeftButtonPressed)
        {
            // Defensive fallback for platforms that omit the expected release
            // after focus/capture transitions.
            FinishInteraction(saveIfChanged: true);
            e.Handled = true;
            return;
        }

        Point now = e.GetPosition(_canvas);
        double dx = now.X - session.StartPoint.X;
        double dy = now.Y - session.StartPoint.Y;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            // Ignore malformed device coordinates rather than allowing NaN or
            // infinity to enter the persistent Config/DesignElement models.
            e.Handled = true;
            return;
        }

        if (!session.HasStarted)
        {
            if (dx * dx + dy * dy < DragThreshold * DragThreshold)
            {
                e.Handled = true;
                return;
            }
            session.HasStarted = true;
        }

        LayoutBounds next;
        if (session.Handle.HasValue)
        {
            bool preserveAspect = ShouldPreserveAspect(session.Target, session.Handle.Value,
                (e.KeyModifiers & KeyModifiers.Shift) != 0);
            next = LayoutGeometry.Resize(session.StartBounds, session.Handle.Value,
                dx, dy, preserveAspect, session.Target.MinimumWidth, session.Target.MinimumHeight,
                _canvas.Width, _canvas.Height);
        }
        else
        {
            next = LayoutGeometry.Move(session.StartBounds, dx, dy, _canvas.Width, _canvas.Height);
        }

        ApplyTargetGeometry(session, next);
        session.GeometryChanged = HasGeometryChanged(session);
        UpdateSelectionOverlay();
        e.Handled = true;
    }

    private void Canvas_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!IsEnabled) return;

        // Consume releases for every button/pointer while editing, including
        // secondary buttons pressed during a left-button drag. Only the pointer
        // that began the active left-button gesture may finalize that session.
        e.Handled = true;
        e.PreventGestureRecognition();

        DragSession? session = _session;
        if (session is null || !ReferenceEquals(e.Pointer, session.Pointer) ||
            e.InitialPressMouseButton != MouseButton.Left)
            return;

        FinishInteraction(saveIfChanged: true);
    }

    private void Canvas_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        DragSession? session = _session;
        if (session is null || !ReferenceEquals(e.Pointer, session.Pointer))
            return;

        // Capture loss commits the last valid live geometry. FinishInteraction
        // clears the session before doing anything else, preventing a duplicate
        // save when normal release and capture-loss notifications race.
        FinishInteraction(saveIfChanged: true, releaseCapture: false);
    }

    private void BeginInteraction(LayoutTarget target, ResizeHandle? handle, Point startPoint, IPointer pointer)
    {
        if (_session is not null || !IsTargetValid(target)) return;

        _selected = target;
        Config? config = target.BuiltInControl.HasValue ? _getConfig(target.BuiltInControl.Value) : null;
        LayoutBounds bounds = GetCurrentBounds(target);
        _session = new DragSession(
            target, handle, startPoint, bounds, config,
            config?.FontSize ?? 0, config?.ContentScale ?? 1,
            config?.Right ?? double.NaN, pointer);

        pointer.Capture(_canvas);
        _canvas.Focus();
        UpdateSelectionOverlay();
        UpdateSelectedStatus(target, handle.HasValue);
    }

    private void FinishInteraction(bool saveIfChanged, bool releaseCapture = true)
    {
        DragSession? session = _session;
        if (session is null) return;

        // Clear first: Capture(null) can synchronously raise PointerCaptureLost.
        _session = null;
        if (releaseCapture)
            session.Pointer.Capture(null);

        if (saveIfChanged && session.GeometryChanged && IsTargetValid(session.Target))
            _save();

        UpdateSelectionOverlay();
        if (_selected is not null)
            UpdateSelectedStatus(_selected, false);
        else
            SetIdleStatus();
    }

    private bool IsTargetValid(LayoutTarget target)
    {
        if (!_targetsByControl.TryGetValue(target.Visual, out LayoutTarget? registered) ||
            !ReferenceEquals(registered, target))
            return false;

        return !target.IsCustomDesign || target.IsCurrent?.Invoke() == true;
    }

    private LayoutTarget? FindTarget(Visual? source)
    {
        // The source is the topmost hit-tested visual. Walking toward the canvas
        // finds its registered root, including clicks on nested template content.
        while (source is not null && !ReferenceEquals(source, _canvas))
        {
            if (source is Control control && _targetsByControl.TryGetValue(control, out LayoutTarget? target))
                return target;
            source = source.GetVisualParent();
        }
        return null;
    }

    private ResizeHandle? FindResizeHandle(Visual? source)
    {
        while (source is not null && !ReferenceEquals(source, _canvas))
        {
            if (source is Control control)
            {
                foreach (KeyValuePair<ResizeHandle, Border> pair in _handles)
                    if (ReferenceEquals(pair.Value, control)) return pair.Key;
            }
            source = source.GetVisualParent();
        }
        return null;
    }

    private void ApplyTargetGeometry(DragSession session, LayoutBounds bounds)
    {
        if (session.Target.IsCustomDesign)
        {
            DesignElement design = session.Target.Design!;
            design.Left = bounds.Left;
            design.Top = bounds.Top;
            design.Width = bounds.Width;
            design.Height = bounds.Height;
            _applyCustomGeometry?.Invoke(design);
            return;
        }

        UserInterface id = session.Target.BuiltInControl!.Value;
        Config config = session.StartConfig!;
        if (session.Handle.HasValue)
        {
            ApplyBuiltInResize(session, bounds);
        }
        else
        {
            bool naturalSize = id is UserInterface.TitleBox or UserInterface.AliasBox;
            double width = naturalSize || double.IsNaN(config.Width) ? double.NaN : bounds.Width;
            double height = naturalSize || double.IsNaN(config.Height) ? double.NaN : bounds.Height;
            config.SetLayout(bounds.Left, bounds.Top, width, height,
                right: GetRightAnchor(id, config, bounds));
        }

        Apply(id, _surfaces[id], config);
    }

    private bool HasGeometryChanged(DragSession session)
    {
        if (session.Target.Design is DesignElement design)
        {
            return !NearlyEqual(design.Left, session.StartBounds.Left) ||
                   !NearlyEqual(design.Top, session.StartBounds.Top) ||
                   !NearlyEqual(design.Width, session.StartBounds.Width) ||
                   !NearlyEqual(design.Height, session.StartBounds.Height);
        }

        Config config = session.StartConfig!;
        return !NearlyEqual(config.Left, session.StartConfigLeft) ||
               !NearlyEqual(config.Top, session.StartConfigTop) ||
               !NearlyEqual(config.Width, session.StartConfigWidth) ||
               !NearlyEqual(config.Height, session.StartConfigHeight) ||
               !NearlyEqual(config.Right, session.StartRight) ||
               !NearlyEqual(config.FontSize, session.StartFontSize) ||
               !NearlyEqual(config.ContentScale, session.StartContentScale);
    }

    private static bool NearlyEqual(double left, double right)
    {
        if (double.IsNaN(left) && double.IsNaN(right)) return true;
        return Math.Abs(left - right) <= 0.0001;
    }

    private void ApplyBuiltInResize(DragSession session, LayoutBounds bounds)
    {
        UserInterface control = session.Target.BuiltInControl!.Value;
        Config config = session.StartConfig!;
        double widthScale = bounds.Width / Math.Max(1, session.StartBounds.Width);
        double heightScale = bounds.Height / Math.Max(1, session.StartBounds.Height);
        double scale = Math.Clamp(Math.Sqrt(widthScale * heightScale), FontScaleMinimum, FontScaleMaximum);
        ResizeHandle handle = session.Handle!.Value;

        if (control == UserInterface.TitleBox)
        {
            scale = handle switch
            {
                ResizeHandle.East or ResizeHandle.West => widthScale,
                ResizeHandle.North or ResizeHandle.South => heightScale,
                _ => scale
            };
            double fontSize = Math.Clamp(session.StartFontSize * Math.Clamp(scale, FontScaleMinimum, FontScaleMaximum), 6, 240);
            config.SetLayout(bounds.Left, bounds.Top, double.NaN, double.NaN, fontSize: fontSize);
        }
        else if (control == UserInterface.AliasBox)
        {
            // AliasBox remains content-sized; the gesture changes font size only.
            double fontSize = Math.Clamp(session.StartFontSize * scale, 6, 240);
            config.SetLayout(bounds.Left, bounds.Top, double.NaN, double.NaN, fontSize: fontSize);
        }
        else if (control is UserInterface.TranslationBox or UserInterface.FrequencyBox or UserInterface.ModeBox)
        {
            double fontSize = Math.Clamp(session.StartFontSize * scale, 6, 240);
            config.SetLayout(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                fontSize: fontSize, right: GetResizeRightAnchor(session));
        }
        else if (control is UserInterface.RightList or UserInterface.BottomList)
        {
            double contentScale = Math.Clamp(session.StartContentScale * scale, 0.35, 4.0);
            config.SetLayout(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                contentScale: contentScale, right: GetResizeRightAnchor(session));
        }
        else
        {
            config.SetLayout(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                right: GetResizeRightAnchor(session));
        }
    }

    private LayoutBounds GetCurrentBounds(LayoutTarget target)
    {
        if (target.Design is DesignElement design)
            return new LayoutBounds(design.Left, design.Top, design.Width, design.Height);

        UserInterface id = target.BuiltInControl!.Value;
        Config config = _getConfig(id);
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
        if (!IsEnabled || _selected is null || !IsTargetValid(_selected))
        {
            HideSelectionOverlay();
            return;
        }

        LayoutBounds bounds = GetCurrentBounds(_selected);
        _outline.IsVisible = true;
        _outline.Width = Math.Max(1, bounds.Width);
        _outline.Height = Math.Max(1, bounds.Height);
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

    private void HideSelectionOverlay()
    {
        _outline.IsVisible = false;
        foreach (Border handle in _handles.Values) handle.IsVisible = false;
    }

    private void PlaceHandle(ResizeHandle handle, double x, double y)
    {
        if (!_handles.TryGetValue(handle, out Border? element)) return;
        element.IsVisible = true;
        Canvas.SetLeft(element, x - HandleSize / 2);
        Canvas.SetTop(element, y - HandleSize / 2);
    }

    private void UpdateSelectedStatus(LayoutTarget target, bool resizing)
    {
        string identity = target.Design is DesignElement design
            ? $"DESIGN: {design.Name} ({design.Kind})"
            : target.Name;
        string resizeHint = target.Design?.Kind is DesignKind.Circle or DesignKind.Image
            ? "Corner: proportional  |  Shift: free resize"
            : target.BuiltInControl == UserInterface.TitleBox
                ? "Corner: proportional"
                : target.BuiltInControl.HasValue
                    ? "Corner: proportional  |  Shift: free resize"
                    : "Corner: free resize";

        _status.Text = resizing
            ? $"FREEMOVE  |  {identity}  |  Resize: 8 handles  |  {resizeHint}  |  Esc: exit"
            : $"FREEMOVE  |  {identity}  |  Drag: move  |  {resizeHint}  |  Esc: exit";
    }

    private void SetIdleStatus() => _status.Text = IsEnabled
        ? "FREEMOVE  |  Select a surface or design  |  Shift: free corner resize  |  Esc: exit"
        : string.Empty;

    private static bool ShouldPreserveAspect(LayoutTarget target, ResizeHandle handle, bool shiftPressed)
    {
        if (!LayoutGeometry.IsCorner(handle)) return false;

        if (target.BuiltInControl.HasValue)
        {
            // Preserve the pre-existing built-in convention exactly: TitleBox
            // always keeps its proportions; all other built-ins use Shift to
            // choose between proportional and free corner resizing.
            return target.BuiltInControl == UserInterface.TitleBox || !shiftPressed;
        }

        if (shiftPressed) return false;

        // Only custom kinds with a meaningful intrinsic proportion are locked.
        // Ordinary panels and interactive controls remain independently resizable.
        return target.Design?.Kind is DesignKind.Circle or DesignKind.Image;
    }

    private static bool UsesRightAnchor(UserInterface id) =>
        id is UserInterface.ModeBox or UserInterface.BufferBox;

    private static double GetRightOffset(Config config) =>
        double.IsFinite(config.Right) ? config.Right : 40;

    private static double? GetResizeRightAnchor(DragSession session) =>
        session.Target.BuiltInControl.HasValue && UsesRightAnchor(session.Target.BuiltInControl.Value)
            ? GetRightOffset(session.StartConfig!)
            : null;

    private double? GetRightAnchor(UserInterface id, Config config, LayoutBounds bounds) =>
        UsesRightAnchor(id) ? _canvas.Width - bounds.Right : null;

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
        double.IsFinite(configuredLimit) && configuredLimit > 0 ? configuredLimit : canvasLimit;

    private static TextAlignment ParseAlignment(string value) => value.ToLowerInvariant() switch
    {
        "center" => TextAlignment.Center,
        "right" => TextAlignment.Right,
        "justify" => TextAlignment.Justify,
        _ => TextAlignment.Left
    };

    private static (double Width, double Height) MinimumSize(UserInterface control) => control switch
    {
        UserInterface.TitleBox => (1, 1),
        UserInterface.TranslationBox => (90, 26),
        UserInterface.FrequencyBox => (90, 24),
        UserInterface.AliasBox => (1, 24),
        UserInterface.HintBox => (1, 24),
        UserInterface.ModeBox => (80, 28),
        UserInterface.VerseBox => (240, 120),
        UserInterface.GuidedHud => (120, 36),
        UserInterface.RightList => (85, 180),
        UserInterface.BottomList => (160, 42),
        _ => (40, 30)
    };

    private static (double Width, double Height) MinimumSize(DesignElement design) => design.Kind switch
    {
        DesignKind.Line => (1, 1),
        DesignKind.Circle => (12, 12),
        DesignKind.Image => (16, 16),
        DesignKind.Text or DesignKind.Label => (24, 20),
        DesignKind.Button or DesignKind.CheckBox or DesignKind.RadioButton => (40, 24),
        DesignKind.TextBox or DesignKind.ListBox or DesignKind.ComboBox or DesignKind.ScrollView => (48, 30),
        DesignKind.ProgressBar or DesignKind.Slider => (48, 18),
        _ => (16, 16)
    };

    private void ApplyEditingHitTestBackgrounds()
    {
        foreach (Control control in _surfaces.Values)
        {
            if (control is TextBlock text)
            {
                _textBackgrounds.TryAdd(text, text.Background);
                text.Background = Brushes.Transparent;
            }
            else if (control is Border border)
            {
                _controlBackgrounds.TryAdd(border, border.Background);
                if (border.Background is null) border.Background = Brushes.Transparent;
            }
        }
    }

    private void RestoreEditingHitTestBackgrounds()
    {
        foreach ((TextBlock text, IBrush? background) in _textBackgrounds)
            text.Background = background;
        _textBackgrounds.Clear();

        foreach ((Control control, IBrush? background) in _controlBackgrounds)
            if (control is Border border) border.Background = background;
        _controlBackgrounds.Clear();
    }

    private void FinishInteractionOnDispose()
    {
        FinishInteraction(saveIfChanged: false);
        _selected = null;
        HideSelectionOverlay();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        FinishInteractionOnDispose();

        _canvas.RemoveHandler(InputElement.PointerPressedEvent, Canvas_PointerPressed);
        _canvas.PointerMoved -= Canvas_PointerMoved;
        _canvas.RemoveHandler(InputElement.PointerReleasedEvent, Canvas_PointerReleased);
        _canvas.RemoveHandler(InputElement.PointerCaptureLostEvent, Canvas_PointerCaptureLost);
        _canvas.RemoveHandler(InputElement.PointerWheelChangedEvent, Canvas_PointerWheelChanged);

        foreach ((TextBlock text, IBrush? background) in _textBackgrounds)
            text.Background = background;
        _textBackgrounds.Clear();
        foreach ((Control control, IBrush? background) in _controlBackgrounds)
            if (control is Border border) border.Background = background;
        _controlBackgrounds.Clear();
        _customTargets.Clear();
        _targetsByControl.Clear();
        _isCustomTargetCurrent = null;
        _applyCustomGeometry = null;
    }

    private sealed class DragSession
    {
        public LayoutTarget Target { get; }
        public ResizeHandle? Handle { get; }
        public Point StartPoint { get; }
        public LayoutBounds StartBounds { get; }
        public Config? StartConfig { get; }
        public double StartFontSize { get; }
        public double StartContentScale { get; }
        public double StartRight { get; }
        public double StartConfigLeft { get; }
        public double StartConfigTop { get; }
        public double StartConfigWidth { get; }
        public double StartConfigHeight { get; }
        public IPointer Pointer { get; }
        public bool HasStarted { get; set; }
        public bool GeometryChanged { get; set; }

        public DragSession(
            LayoutTarget target,
            ResizeHandle? handle,
            Point startPoint,
            LayoutBounds startBounds,
            Config? startConfig,
            double startFontSize,
            double startContentScale,
            double startRight,
            IPointer pointer)
        {
            Target = target;
            Handle = handle;
            StartPoint = startPoint;
            StartBounds = startBounds;
            StartConfig = startConfig;
            StartFontSize = startFontSize;
            StartContentScale = startContentScale;
            StartRight = startRight;
            StartConfigLeft = startConfig?.Left ?? double.NaN;
            StartConfigTop = startConfig?.Top ?? double.NaN;
            StartConfigWidth = startConfig?.Width ?? double.NaN;
            StartConfigHeight = startConfig?.Height ?? double.NaN;
            Pointer = pointer;
        }
    }
}
