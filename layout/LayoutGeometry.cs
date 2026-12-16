using System;

namespace navigationshurely.layout;

/// <summary>The eight handles displayed around the active layout surface.</summary>
public enum ResizeHandle
{
    NorthWest,
    North,
    NorthEast,
    East,
    SouthEast,
    South,
    SouthWest,
    West
}

/// <summary>Rectangle in the MainCanvas 1920x1080 design coordinate system.</summary>
public readonly record struct LayoutBounds(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>Pure geometry helpers; this class knows nothing about Avalonia or profiles.</summary>
public static class LayoutGeometry
{
    public static LayoutBounds Constrain(LayoutBounds bounds, double minWidth, double minHeight, double canvasWidth, double canvasHeight)
    {
        ValidateCanvas(canvasWidth, canvasHeight);
        minWidth = Math.Clamp(minWidth, 1, canvasWidth);
        minHeight = Math.Clamp(minHeight, 1, canvasHeight);
        double width = Math.Clamp(double.IsFinite(bounds.Width) ? bounds.Width : minWidth, minWidth, canvasWidth);
        double height = Math.Clamp(double.IsFinite(bounds.Height) ? bounds.Height : minHeight, minHeight, canvasHeight);
        double left = Math.Clamp(double.IsFinite(bounds.Left) ? bounds.Left : 0, 0, canvasWidth - width);
        double top = Math.Clamp(double.IsFinite(bounds.Top) ? bounds.Top : 0, 0, canvasHeight - height);
        return new LayoutBounds(left, top, width, height);
    }

    public static LayoutBounds Move(LayoutBounds original, double dx, double dy, double canvasWidth, double canvasHeight)
    {
        LayoutBounds bounds = Constrain(original, 1, 1, canvasWidth, canvasHeight);
        return bounds with
        {
            Left = Math.Clamp(bounds.Left + dx, 0, canvasWidth - bounds.Width),
            Top = Math.Clamp(bounds.Top + dy, 0, canvasHeight - bounds.Height)
        };
    }

    public static LayoutBounds Resize(
        LayoutBounds original,
        ResizeHandle handle,
        double dx,
        double dy,
        bool preserveAspectRatio,
        double minWidth,
        double minHeight,
        double canvasWidth,
        double canvasHeight)
    {
        original = Constrain(original, minWidth, minHeight, canvasWidth, canvasHeight);
        minWidth = Math.Clamp(minWidth, 1, canvasWidth);
        minHeight = Math.Clamp(minHeight, 1, canvasHeight);

        bool west = handle is ResizeHandle.NorthWest or ResizeHandle.West or ResizeHandle.SouthWest;
        bool east = handle is ResizeHandle.NorthEast or ResizeHandle.East or ResizeHandle.SouthEast;
        bool north = handle is ResizeHandle.NorthWest or ResizeHandle.North or ResizeHandle.NorthEast;
        bool south = handle is ResizeHandle.SouthWest or ResizeHandle.South or ResizeHandle.SouthEast;
        bool corner = (west || east) && (north || south);

        double left = original.Left;
        double top = original.Top;
        double right = original.Right;
        double bottom = original.Bottom;

        if (corner && preserveAspectRatio)
        {
            double requestedWidth = original.Width + (east ? dx : -dx);
            double requestedHeight = original.Height + (south ? dy : -dy);
            double widthRatio = requestedWidth / original.Width;
            double heightRatio = requestedHeight / original.Height;
            double scale = (widthRatio * original.Width * original.Width + heightRatio * original.Height * original.Height) /
                           (original.Width * original.Width + original.Height * original.Height);

            double anchorX = west ? original.Right : original.Left;
            double anchorY = north ? original.Bottom : original.Top;
            double maxWidth = west ? anchorX : canvasWidth - anchorX;
            double maxHeight = north ? anchorY : canvasHeight - anchorY;
            double minScale = Math.Max(minWidth / original.Width, minHeight / original.Height);
            double maxScale = Math.Min(maxWidth / original.Width, maxHeight / original.Height);
            maxScale = Math.Max(minScale, maxScale);
            scale = Math.Clamp(scale, minScale, maxScale);

            double width = original.Width * scale;
            double height = original.Height * scale;
            left = west ? anchorX - width : anchorX;
            top = north ? anchorY - height : anchorY;
            return new LayoutBounds(left, top, width, height);
        }

        if (west) left = Math.Clamp(original.Left + dx, 0, right - minWidth);
        else if (east) right = Math.Clamp(original.Right + dx, left + minWidth, canvasWidth);

        if (north) top = Math.Clamp(original.Top + dy, 0, bottom - minHeight);
        else if (south) bottom = Math.Clamp(original.Bottom + dy, top + minHeight, canvasHeight);

        return new LayoutBounds(left, top, right - left, bottom - top);
    }

    public static bool IsCorner(ResizeHandle handle) => handle is
        ResizeHandle.NorthWest or ResizeHandle.NorthEast or ResizeHandle.SouthEast or ResizeHandle.SouthWest;

    private static void ValidateCanvas(double width, double height)
    {
        if (!double.IsFinite(width) || width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (!double.IsFinite(height) || height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
    }
}
