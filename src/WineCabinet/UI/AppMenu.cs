using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;

namespace WineCabinet;

internal static class AppMenu
{
    private static readonly ConditionalWeakTable<ContextMenuStrip, ThemeHolder> Holders = new();

    public static ContextMenuStrip Create()
    {
        var palette = AppTheme.Current;
        var holder = new ThemeHolder(palette);
        var font = new Font("Segoe UI Variable Text", 9.25f, FontStyle.Regular);
        var renderer = new MenuRenderer(holder);
        var menu = new ContextMenuStrip
        {
            BackColor = palette.MenuBackground,
            ForeColor = palette.MenuText,
            Font = font,
            ShowImageMargin = false,
            Padding = new Padding(6),
            Renderer = renderer
        };
        Holders.Add(menu, holder);

        menu.Opening += (_, _) => ApplyTheme(menu, AppTheme.Current);
        menu.Opened += (_, _) => ApplySurfaceChrome(menu, holder.Palette);
        menu.Disposed += (_, _) =>
        {
            var region = menu.Region;
            menu.Region = null;
            region?.Dispose();
            font.Dispose();
        };
        menu.ItemAdded += (_, e) =>
        {
            if (e.Item is null) return;
            e.Item.Padding = new Padding(12, 6, 16, 6);
            if (e.Item is ToolStripMenuItem item)
            {
                item.DropDown.BackColor = holder.Palette.MenuBackground;
                item.DropDown.ForeColor = holder.Palette.MenuText;
                item.DropDown.Font = menu.Font;
                item.DropDown.Padding = menu.Padding;
                item.DropDown.Renderer = menu.Renderer;
                item.DropDown.Opened += (_, _) => ApplySurfaceChrome(item.DropDown, holder.Palette);
                item.DropDown.Disposed += (_, _) =>
                {
                    var region = item.DropDown.Region;
                    item.DropDown.Region = null;
                    region?.Dispose();
                };
            }
        };
        return menu;
    }

    internal static void ApplyTheme(ContextMenuStrip menu, ThemePalette palette)
    {
        if (Holders.TryGetValue(menu, out var holder))
            holder.Palette = palette;

        menu.BackColor = palette.MenuBackground;
        menu.ForeColor = palette.MenuText;
        foreach (ToolStripItem entry in menu.Items)
        {
            if (entry is ToolStripMenuItem subItem && subItem.HasDropDownItems)
            {
                subItem.DropDown.BackColor = palette.MenuBackground;
                subItem.DropDown.ForeColor = palette.MenuText;
            }
        }
    }

    private static void ApplySurfaceChrome(ToolStrip strip, ThemePalette palette)
    {
        if (strip.IsHandleCreated)
        {
            DwmHelper.ApplyDarkMode(strip.Handle, palette.IsDark);
            DwmHelper.ApplyBorderColor(strip.Handle, palette.MenuBorder);
            if (DwmHelper.ApplyRoundedCorners(strip.Handle, small: true))
            {
                var previous = strip.Region;
                strip.Region = null;
                previous?.Dispose();
                return;
            }
        }

        ApplyRoundedRegion(strip);
    }

    private static void ApplyRoundedRegion(ToolStrip strip)
    {
        if (strip.Width < 2 || strip.Height < 2) return;
        using var path = RoundedRectangle(new Rectangle(0, 0, strip.Width, strip.Height), 10);
        var previous = strip.Region;
        strip.Region = new Region(path);
        previous?.Dispose();
    }

    private static GraphicsPath RoundedRectangle(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        if (d < 1)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class ThemeHolder(ThemePalette palette)
    {
        public ThemePalette Palette = palette;
    }

    private sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        private readonly ThemeHolder _holder;

        public MenuRenderer(ThemeHolder holder) : base(new MenuColors(holder))
        {
            _holder = holder;
            RoundedEdges = true;
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled || e.Item.Width <= 8 || e.Item.Height <= 6) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = RoundedRectangle(new Rectangle(3, 2, e.Item.Width - 6, e.Item.Height - 4), 7);
            using var brush = new SolidBrush(_holder.Palette.MenuHoverBackground);
            e.Graphics.FillPath(brush, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var palette = _holder.Palette;
            if (!e.Item.Enabled)
                e.TextColor = palette.TextSecondary;
            else
                e.TextColor = e.Item.Selected ? palette.MenuHoverText : palette.MenuText;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(_holder.Palette.MenuSeparator);
            e.Graphics.DrawLine(pen, 10, e.Item.Height / 2, e.Item.Width - 10, e.Item.Height / 2);
        }
    }

    private sealed class MenuColors(ThemeHolder holder) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => holder.Palette.MenuBackground;
        public override Color MenuBorder => holder.Palette.MenuBorder;
        public override Color ImageMarginGradientBegin => ToolStripDropDownBackground;
        public override Color ImageMarginGradientMiddle => ToolStripDropDownBackground;
        public override Color ImageMarginGradientEnd => ToolStripDropDownBackground;
    }
}
