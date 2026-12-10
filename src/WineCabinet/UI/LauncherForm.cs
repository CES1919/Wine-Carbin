using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace WineCabinet;

internal sealed class LauncherForm : Form
{
    private const int LogicalIconSize = 96;
    private const int WmSettingChange = 0x001A;
    private const int WsExLayered = 0x00080000;
    private const int WsExToolWindow = 0x00000080;

    private readonly ShortcutLibrary _library;
    private readonly FlyoutForm _flyout;
    private readonly EmbeddedImage? _launcherArtwork;
    private readonly Image? _launcherImage;
    private readonly EventHandler? _animationHandler;
    private readonly ContextMenuStrip _appMenu;
    private readonly LauncherPlacement _placement;
    private readonly NotifyIcon? _trayIcon;
    private readonly Icon? _trayIconImage;
    private LibraryFileWatcher? _fileWatcher;
    private ThemePalette _theme;
    private bool _hasExplicitPlacement;
    private Point _initialLocation;
    private bool _hovered;
    private bool _pressed;
    private bool _dragging;
    private bool _dragMoved;
    private Point _pointerDownAt;
    private Point _dragOffset;

    private int ScaledIconSize => DpiScale.Scale(LogicalIconSize, DeviceDpi);

    public LauncherForm(ShortcutLibrary library) : this(library, LauncherPlacement.Load())
    {
    }

    internal LauncherForm(ShortcutLibrary library, LauncherPlacement placement)
    {
        _library = library;
        _placement = placement;
        _hasExplicitPlacement = placement.Location.HasValue;
        _theme = AppTheme.Current;
        _appMenu = AppMenu.Create();
        AppMenu.ApplyTheme(_appMenu, _theme);
        _flyout = new FlyoutForm(library, this);

        Text = "Wine Cabinet";
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = false;
        AllowDrop = true;
        DoubleBuffered = true;
        var initialSize = ScaledIconSize;
        ClientSize = new Size(initialSize, initialSize);
        MinimumSize = new Size(initialSize, initialSize);
        MaximumSize = new Size(initialSize, initialSize);
        Size = new Size(initialSize, initialSize);
        BackColor = _theme.LauncherSurface;
        StartPosition = FormStartPosition.Manual;

        _launcherArtwork = EmbeddedImage.LoadLauncher();
        _launcherImage = _launcherArtwork?.Image;
        if (_launcherImage is not null)
        {
            _animationHandler = (_, _) =>
            {
                if (!IsDisposed && IsHandleCreated)
                    try { BeginInvoke(RenderLayered); } catch (InvalidOperationException) { }
            };
            ImageAnimator.Animate(_launcherImage, _animationHandler);
        }

        HandleCreated += (_, _) => RenderLayered();
        Load += (_, _) =>
        {
            ApplyScaledSize();
            var workingAreas = Screen.AllScreens.Select(screen => screen.WorkingArea).ToArray();
            var rightExtent = _flyout.CurrentExpandedSize.Width - _flyout.CurrentAnchorOffset;
            Location = _placement.Location is { } saved &&
                       LauncherPlacementRules.TryRestore(saved, Size, workingAreas, out var restored)
                ? restored
                : LauncherPlacementRules.DefaultLocation(Size, rightExtent, Screen.PrimaryScreen!.WorkingArea);
            _initialLocation = Location;
            RenderLayered();
        };
        Shown += (_, _) =>
        {
            _fileWatcher ??= new LibraryFileWatcher(_library, this);
            RenderLayered();
            _flyout.PrewarmIcons();
        };
        SizeChanged += (_, _) => RenderLayered();
        DpiChanged += (_, _) =>
        {
            ApplyScaledSize();
            var area = Screen.FromHandle(Handle).WorkingArea;
            Location = new Point(
                Math.Clamp(Location.X, area.Left, Math.Max(area.Left, area.Right - Width)),
                Math.Clamp(Location.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
            RenderLayered();
            _flyout.RefreshDpi();
            _flyout.Reposition(new Point(Left + Width / 2, Top + Height / 2));
        };
        MouseEnter += (_, _) =>
        {
            if (!_hovered)
            {
                _hovered = true;
                RenderLayered();
            }
        };
        MouseLeave += (_, _) =>
        {
            if (_hovered)
            {
                _hovered = false;
                RenderLayered();
            }
            if (!_dragging && _flyout.Visible) ScheduleFlyoutHide();
        };
        MouseDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseUp += OnMouseUp;
        MouseCaptureChanged += (_, _) =>
        {
            if (!Capture && _dragging) EndExternalMove();
        };
        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;
        FormClosed += (_, _) =>
        {
            PersistPlacement();
            _fileWatcher?.Dispose();
            _trayIcon?.Dispose();
            _trayIconImage?.Dispose();
            _flyout.Close();
            if (!_flyout.IsDisposed) _flyout.Dispose();
            _appMenu.Dispose();
            if (_launcherImage is not null)
            {
                if (_animationHandler is not null) ImageAnimator.StopAnimate(_launcherImage, _animationHandler);
                _launcherArtwork?.Dispose();
            }
        };

        _appMenu.Opening += (_, _) => _flyout.SetContextMenuOpen(true);
        _appMenu.Closed += (_, _) => _flyout.SetContextMenuOpen(false);
        _appMenu.Items.Add("打开图标面板", null, (_, _) => ShowFlyout());
        _flyout.AddGridModeMenuItem(_appMenu);
        _appMenu.Items.Add(new ToolStripSeparator());
        _appMenu.Items.Add("Exit Wine Cabinet", null, (_, _) => ExitApplication());
        ContextMenuStrip = _appMenu;

        // The tray icon is optional: a notification-area failure must not stop the launcher.
        _trayIcon = TryCreateTrayIcon(_launcherImage, _appMenu, out _trayIconImage);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExLayered | WsExToolWindow;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WmSettingChange)
        {
            var next = AppTheme.Current;
            if (next.IsDark != _theme.IsDark)
            {
                _theme = next;
                BackColor = _theme.LauncherSurface;
                AppMenu.ApplyTheme(_appMenu, _theme);
                RenderLayered();
                _flyout.RefreshTheme();
            }
        }
    }

    private void ApplyScaledSize()
    {
        var scaled = ScaledIconSize;
        var target = new Size(scaled, scaled);
        if (Size == target && MinimumSize == target && MaximumSize == target) return;
        MinimumSize = target;
        MaximumSize = target;
        Size = target;
    }

    private NotifyIcon? TryCreateTrayIcon(Image? artwork, ContextMenuStrip menu, out Icon? icon)
    {
        icon = null;
        try
        {
            icon = TrayIconFactory.Create(artwork, SystemInformation.SmallIconSize);
            var trayIcon = new NotifyIcon
            {
                Text = "Wine Cabinet",
                Icon = icon,
                ContextMenuStrip = menu,
                Visible = true
            };
            trayIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left) ToggleFlyout();
            };
            return trayIcon;
        }
        catch
        {
            icon?.Dispose();
            icon = null;
            return null;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _flyout.AllowClose = true;
        base.OnFormClosing(e);
    }

    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
    {
        if ((specified & BoundsSpecified.Size) != 0)
        {
            var scaled = ScaledIconSize;
            width = scaled;
            height = scaled;
        }
        base.SetBoundsCore(x, y, width, height, specified);
    }

    public void ShowFlyout()
    {
        _flyout.CancelHide();
        _flyout.ShowExpanded(new Point(Left + Width / 2, Top + Height / 2));
    }

    private void ToggleFlyout()
    {
        if (_flyout.Visible) _flyout.Collapse();
        else ShowFlyout();
    }

    public void ScheduleFlyoutHide() => _flyout.ScheduleHide();

    public void BeginExternalMove(Point screenPoint)
    {
        _dragging = true;
        _dragMoved = false;
        _pointerDownAt = screenPoint;
        _dragOffset = new Point(screenPoint.X - Left, screenPoint.Y - Top);
        Capture = true;
    }

    public void MoveExternal(Point screenPoint)
    {
        if (!_dragging) return;
        var area = Screen.FromPoint(screenPoint).WorkingArea;
        var next = new Point(
            Math.Clamp(screenPoint.X - _dragOffset.X, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(screenPoint.Y - _dragOffset.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
        Location = next;
        _flyout.Reposition(new Point(Left + Width / 2, Top + Height / 2));
    }

    public void EndExternalMove()
    {
        var moved = _dragMoved || Location != _initialLocation;
        _dragging = false;
        _dragMoved = false;
        _pressed = false;
        if (Capture) Capture = false;
        if (moved) _hasExplicitPlacement = true;
        PersistPlacement();
        RenderLayered();
    }

    private void PersistPlacement()
    {
        if (!_hasExplicitPlacement && Location == _initialLocation) return;
        if (_placement.Location == Location) return;
        _hasExplicitPlacement = true;
        _placement.TrySave(Location);
    }

    private void OnMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _dragging = true;
        _dragMoved = false;
        _pressed = true;
        _pointerDownAt = Cursor.Position;
        _dragOffset = e.Location;
        Capture = true;
        RenderLayered();
    }

    private void OnMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !_dragging) return;
        var wasClick = !_dragMoved;
        EndExternalMove();
        if (wasClick) ToggleFlyout();
    }

    private void OnMouseMove(object? sender, MouseEventArgs e)
    {
        if (!_dragging || e.Button != MouseButtons.Left) return;
        if (!_dragMoved)
        {
            var dragSize = SystemInformation.DragSize;
            if (Math.Abs(Cursor.Position.X - _pointerDownAt.X) < dragSize.Width &&
                Math.Abs(Cursor.Position.Y - _pointerDownAt.Y) < dragSize.Height)
                return;
            _dragMoved = true;
            _pressed = false;
            RenderLayered();
        }
        MoveExternal(Cursor.Position);
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true ||
            e.Data?.GetDataPresent(ShellDropHelper.ShellIdListFormat) == true)
        {
            EndExternalMove();
            e.Effect = DragDropEffects.Move;
        }
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        try
        {
            string? warning = null;
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                var result = _library.AddFiles(files);
                warning = result.warning;
            }
            else if (e.Data is not null)
            {
                var result = _library.AddDroppedShellItems(ShellDropHelper.ReadShellItems(e.Data));
                warning = result.warning;
            }
            ShowFlyout();
            if (warning is not null)
                MessageBox.Show(warning, "Wine Cabinet", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"收纳失败：{ex.Message}", "Wine Cabinet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RenderLayered()
    {
        if (!IsHandleCreated || IsDisposed || Width <= 0 || Height <= 0) return;

        using var surface = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(surface))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            var scale = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
            var shadowPad = 5f * scale;
            var pressOffset = _pressed && !_dragMoved ? 1.5f * scale : 0f;
            var cardRect = new RectangleF(
                shadowPad + pressOffset,
                shadowPad - 1f * scale + pressOffset,
                Math.Max(8f, Width - shadowPad * 2f - pressOffset * 2f),
                Math.Max(8f, Height - shadowPad * 2f - pressOffset * 2f));
            var outerRadius = 15f * scale;

            // Multi-pass soft drop shadow under the floating card.
            for (var layer = 4; layer >= 1; layer--)
            {
                var expand = layer * 1.1f * scale;
                var shadowRect = new RectangleF(
                    cardRect.X - expand * 0.45f,
                    cardRect.Y + layer * 0.9f * scale,
                    cardRect.Width + expand * 0.9f,
                    cardRect.Height + expand * 0.9f);
                var shadowAlpha = _theme.IsDark ? 18 + (5 - layer) * 6 : 7 + (5 - layer) * 5;
                using var shadowPath = RoundedRectangle(shadowRect, outerRadius + expand * 0.4f);
                using var shadowBrush = new SolidBrush(Color.FromArgb(shadowAlpha, 0, 0, 0));
                g.FillPath(shadowBrush, shadowPath);
            }

            using var cardPath = RoundedRectangle(cardRect, outerRadius);
            using (var surfaceBrush = new SolidBrush(_theme.LauncherSurface))
                g.FillPath(surfaceBrush, cardPath);

            var inset = 3f * scale;
            var innerRect = RectangleF.Inflate(cardRect, -inset, -inset);
            var innerRadius = Math.Max(4f, outerRadius - inset);
            if (innerRect.Width > 2f && innerRect.Height > 2f)
            {
                if (_launcherImage is not null) ImageAnimator.UpdateFrames(_launcherImage);
                using var clipPath = RoundedRectangle(innerRect, innerRadius);
                var state = g.Save();
                g.SetClip(clipPath);
                if (_launcherImage is not null)
                {
                    ArtworkRenderer.DrawContained(g, _launcherImage, Rectangle.Round(innerRect));
                }
                else
                {
                    using var fallbackBrush = new SolidBrush(_theme.LauncherFallbackFill);
                    g.FillRectangle(fallbackBrush, innerRect);
                }
                g.Restore(state);

                using var innerPen = new Pen(_theme.LauncherInnerHighlight, Math.Max(1f, scale));
                g.DrawPath(innerPen, clipPath);
            }

            var borderColor = _hovered ? _theme.LauncherHoverRing : _theme.LauncherBorder;
            using var borderPen = new Pen(borderColor, Math.Max(1f, (_hovered ? 1.4f : 1f) * scale));
            g.DrawPath(borderPen, cardPath);
        }

        DwmHelper.UpdateLayeredBitmap(Handle, surface);
    }

    private static GraphicsPath RoundedRectangle(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (d < 1f)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.Left, rect.Top, d, d, 180f, 90f);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270f, 90f);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    internal void ExitApplication()
    {
        _flyout.AllowClose = true;
        Application.Exit();
    }
}
