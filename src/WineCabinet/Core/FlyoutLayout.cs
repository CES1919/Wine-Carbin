using System.Drawing;

namespace WineCabinet;

internal static class DpiScale
{
    public const int BaseDpi = 96;

    public static int Scale(int logicalPixels, int dpi)
    {
        if (logicalPixels == 0) return 0;
        var effectiveDpi = dpi > 0 ? dpi : BaseDpi;
        return Math.Max(1, (int)Math.Round(logicalPixels * (effectiveDpi / (float)BaseDpi)));
    }

    public static float ScaleF(float logicalPixels, int dpi)
    {
        var effectiveDpi = dpi > 0 ? dpi : BaseDpi;
        return logicalPixels * (effectiveDpi / (float)BaseDpi);
    }
}

internal static class FlyoutLayout
{
    public const int LogicalOuterPadding = 14;
    public const int LogicalCellSize = 110;
    public const int LogicalTileMargin = 5;
    public const int LogicalAnchorOffset = 177;

    public static Size ExpandedSize(int dimension, int dpi)
    {
        if (dimension is not (3 or 4))
            throw new ArgumentOutOfRangeException(nameof(dimension));
        var logical = 24 + dimension * LogicalCellSize;
        var scaled = DpiScale.Scale(logical, dpi);
        return new Size(scaled, scaled);
    }

    public static int AnchorOffset(int dpi) => DpiScale.Scale(LogicalAnchorOffset, dpi);

    public static Rectangle SlotBounds(Rectangle clientRect, int dimension, int slot, int dpi)
    {
        if (dimension is not (3 or 4))
            throw new ArgumentOutOfRangeException(nameof(dimension));
        var totalSlots = dimension * dimension;
        if (slot < 0 || slot >= totalSlots)
            throw new ArgumentOutOfRangeException(nameof(slot));

        var padding = DpiScale.Scale(LogicalOuterPadding, dpi);
        var margin = DpiScale.Scale(LogicalTileMargin, dpi);
        var innerWidth = Math.Max(1, clientRect.Width - padding * 2);
        var innerHeight = Math.Max(1, clientRect.Height - padding * 2);
        var col = slot % dimension;
        var row = slot / dimension;

        var cellLeft = clientRect.Left + padding + (int)Math.Round(col * (innerWidth / (double)dimension));
        var cellRight = clientRect.Left + padding + (int)Math.Round((col + 1) * (innerWidth / (double)dimension));
        var cellTop = clientRect.Top + padding + (int)Math.Round(row * (innerHeight / (double)dimension));
        var cellBottom = clientRect.Top + padding + (int)Math.Round((row + 1) * (innerHeight / (double)dimension));

        var width = Math.Max(1, (cellRight - cellLeft) - margin * 2);
        var height = Math.Max(1, (cellBottom - cellTop) - margin * 2);
        return new Rectangle(cellLeft + margin, cellTop + margin, width, height);
    }

    public static int HitTestSlot(Rectangle clientRect, int dimension, Point point, int dpi)
    {
        if (dimension is not (3 or 4))
            throw new ArgumentOutOfRangeException(nameof(dimension));
        var totalSlots = dimension * dimension;
        for (var slot = 0; slot < totalSlots; slot++)
        {
            if (SlotBounds(clientRect, dimension, slot, dpi).Contains(point))
                return slot;
        }
        return -1;
    }

    public static Rectangle PageBadgeBounds(Rectangle clientRect, int dpi)
    {
        var width = DpiScale.Scale(46, dpi);
        var height = DpiScale.Scale(15, dpi);
        var bottomMargin = DpiScale.Scale(2, dpi);
        return new Rectangle(
            clientRect.Left + (clientRect.Width - width) / 2,
            clientRect.Bottom - height - bottomMargin,
            width,
            height);
    }
}

internal static class FlyoutAnimation
{
    public const double ExpandDurationMs = 240.0;
    public const double CollapseDurationMs = 190.0;

    public static double SlotStaggerDelay(int dimension, int slot)
    {
        if (dimension is not (3 or 4))
            throw new ArgumentOutOfRangeException(nameof(dimension));
        if (slot < 0 || slot >= dimension * dimension)
            throw new ArgumentOutOfRangeException(nameof(slot));

        var center = GridLayoutRules.CenterSlot(dimension);
        var col = slot % dimension;
        var row = slot / dimension;
        var centerCol = center % dimension;
        var centerRow = center / dimension;
        var dx = col - centerCol;
        var dy = row - centerRow;
        var dist = Math.Sqrt(dx * dx + dy * dy);

        if (dist <= 1.05) return 0.0;
        if (dist <= 1.50) return 0.06;
        return 0.12;
    }

    public static double EaseOutQuart(double t)
    {
        var clamped = Math.Clamp(t, 0.0, 1.0);
        return 1.0 - Math.Pow(1.0 - clamped, 4.0);
    }

    public static double EaseInOutCubic(double t)
    {
        var clamped = Math.Clamp(t, 0.0, 1.0);
        return clamped < 0.5
            ? 4.0 * clamped * clamped * clamped
            : 1.0 - Math.Pow(-2.0 * clamped + 2.0, 3.0) / 2.0;
    }

    public static (PointF Position, float Alpha) EvaluateSlot(
        int dimension,
        int slot,
        Rectangle centerRect,
        Rectangle targetRect,
        double progress,
        bool expanding)
    {
        var clamped = Math.Clamp(progress, 0.0, 1.0);
        if (slot == GridLayoutRules.CenterSlot(dimension))
            return (new PointF(centerRect.X, centerRect.Y), Math.Clamp((float)(clamped / 0.25), 0f, 1f));

        var delay = SlotStaggerDelay(dimension, slot);
        double localT;
        if (expanding)
        {
            localT = Math.Clamp((clamped - delay) / (1.0 - delay), 0.0, 1.0);
        }
        else
        {
            var start = 0.12 - delay;
            var retractT = Math.Clamp((1.0 - clamped - start) / (1.0 - start), 0.0, 1.0);
            localT = 1.0 - retractT;
        }

        var moveT = expanding ? EaseOutQuart(localT) : EaseInOutCubic(localT);
        var x = centerRect.X + (float)((targetRect.X - centerRect.X) * moveT);
        var y = centerRect.Y + (float)((targetRect.Y - centerRect.Y) * moveT);
        var alpha = (float)Math.Clamp(localT / 0.48, 0.0, 1.0);
        return (new PointF(x, y), alpha);
    }

    public static (RectangleF BackdropRect, float Alpha) EvaluateBackdrop(
        Rectangle centerRect,
        Rectangle panelRect,
        double progress,
        bool expanding)
    {
        var clamped = Math.Clamp(progress, 0.0, 1.0);
        var t = (float)(expanding ? EaseOutQuart(clamped) : EaseInOutCubic(clamped));
        var startRect = RectangleF.Inflate(centerRect, 6f, 6f);
        var x = startRect.X + (panelRect.X - startRect.X) * t;
        var y = startRect.Y + (panelRect.Y - startRect.Y) * t;
        var width = startRect.Width + (panelRect.Width - startRect.Width) * t;
        var height = startRect.Height + (panelRect.Height - startRect.Height) * t;
        var alpha = (float)Math.Clamp(clamped / 0.45, 0.0, 1.0);
        return (new RectangleF(x, y, width, height), alpha);
    }
}
