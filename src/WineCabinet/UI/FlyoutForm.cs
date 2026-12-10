using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace WineCabinet;

internal sealed class FlyoutForm : Form
{
    private const string InternalDragFormat = "WineCabinet.ShortcutItem";
    private const int WsExLayered = 0x00080000;
    private const int WsExToolWindow = 0x00000080;
    internal const int AnchorOffset = FlyoutLayout.LogicalAnchorOffset;

    private readonly ShortcutLibrary _library;
    private readonly LauncherForm _launcher;
    private readonly GridLayoutSettings _layoutSettings;
    private readonly ShellIconCache _iconCache = new();
    private readonly Font _itemFont;
    private readonly Font _pageFont;
    private readonly StringFormat _centerStringFormat;
    private readonly ContextMenuStrip _centerMenu;
    private readonly EventHandler _libraryChangedHandler;
    private readonly System.Windows.Forms.Timer _hideTimer;
    private readonly System.Windows.Forms.Timer _animationTimer;
    private readonly System.Windows.Forms.Timer _dragEdgeTimer;
    private readonly Stopwatch _animationClock = new();
    private readonly EmbeddedImage? _centerArtwork;
    private readonly Image? _centerImage;
    private readonly EventHandler? _centerAnimationHandler;

    private ThemePalette _theme;
    private List<ShortcutItem> _pageItems = new();
    private Bitmap? _layeredSurface;
    private Bitmap?[]? _animSlotBitmaps;
    private Bitmap? _animEmptyBitmap;
    private Bitmap? _animCenterBitmap;
    private int _cachedLabelHeight;
    private int _cachedLabelDpi;
    private double _animationProgress;
    private double _animationStartProgress;
    private bool _animating;
    private bool _expanding;
    private Point _anchorCenter;
    private bool _contextMenuOpen;
    private int _hoveredSlot = -1;
    private int _pressedSlot = -1;
    private bool _badgeHovered;
    private ShortcutItem? _dragCandidate;
    private ShortcutItem? _draggingItem;
    private ShortcutItem? _dragOverTarget;
    private Point _dragStartScreen;
    private bool _dragStarted;
    private bool _dragCancelled;
    private bool _internalDropCompleted;
    private bool _suppressNextLaunch;
    private ShortcutItem? _pendingDropTarget;
    private bool _edgePageArmed;
    private int _page;
    private int _gridDimension;
    private bool _resourcesDisposed;
    internal bool AllowClose;

    public int CurrentAnchorOffset => FlyoutLayout.AnchorOffset(DeviceDpi);
    public Size CurrentExpandedSize => FlyoutLayout.ExpandedSize(_gridDimension, DeviceDpi);
    private int ShadowMargin => DpiScale.Scale(12, DeviceDpi);
    private Size WindowSurfaceSize
    {
        get
        {
            var panel = CurrentExpandedSize;
            var margin = ShadowMargin * 2;
            return new Size(panel.Width + margin, panel.Height + margin);
        }
    }
    private Rectangle PanelRect
    {
        get
        {
            var panel = CurrentExpandedSize;
            var margin = ShadowMargin;
            return new Rectangle(margin, margin, panel.Width, panel.Height);
        }
    }
    private Rectangle PanelScreenBounds
    {
        get
        {
            var panel = CurrentExpandedSize;
            var margin = ShadowMargin;
            return new Rectangle(Left + margin, Top + margin, panel.Width, panel.Height);
        }
    }

    private int ItemsPerPage => GridLayoutRules.ItemsPerPage(_gridDimension);
    private int CenterSlot => GridLayoutRules.CenterSlot(_gridDimension);
    private int[] ItemSlots => GridLayoutRules.ItemSlots(_gridDimension);

    public FlyoutForm(ShortcutLibrary library, LauncherForm launcher)
    {
        _library = library;
        _launcher = launcher;
        _layoutSettings = GridLayoutSettings.Load();
        _gridDimension = _layoutSettings.Dimension;
        _theme = AppTheme.Current;
        _itemFont = CreateUiFont(8.5f);
        _pageFont = CreateUiFont(7.25f);
        _centerStringFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap,
            HotkeyPrefix = HotkeyPrefix.None
        };
        _centerMenu = CreateCenterMenu();
        _libraryChangedHandler = (_, _) => Rebuild();

        Text = "Wine Cabinet";
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = false;
        AllowDrop = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        ClientSize = WindowSurfaceSize;
        BackColor = _theme.PanelBackground;

        _centerArtwork = EmbeddedImage.LoadLauncher();
        _centerImage = _centerArtwork?.Image;
        if (_centerImage is not null)
        {
            _centerAnimationHandler = (_, _) =>
            {
                if (!IsDisposed && IsHandleCreated)
                    try { BeginInvoke(InvalidateCenterImage); } catch (InvalidOperationException) { }
            };
            ImageAnimator.Animate(_centerImage, _centerAnimationHandler);
        }

        _hideTimer = new System.Windows.Forms.Timer { Interval = 420 };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (!_contextMenuOpen && !_dragStarted && !PanelScreenBounds.Contains(Cursor.Position) && !_launcher.Bounds.Contains(Cursor.Position))
                StartCollapse();
        };
        _animationTimer = new System.Windows.Forms.Timer { Interval = 10 };
        _animationTimer.Tick += AnimateStep;
        _dragEdgeTimer = new System.Windows.Forms.Timer { Interval = 80 };
        _dragEdgeTimer.Tick += (_, _) => CheckDragEdge();

        HandleCreated += (_, _) => { if (Visible) RenderLayered(); };
        MouseEnter += (_, _) => CancelHide();
        MouseLeave += OnCanvasMouseLeave;
        MouseMove += OnCanvasMouseMove;
        MouseDown += OnCanvasMouseDown;
        MouseUp += OnCanvasMouseUp;
        MouseWheel += OnMouseWheel;
        KeyDown += OnCanvasKeyDown;
        DragEnter += OnCanvasDragEnter;
        DragOver += OnCanvasDragOver;
        DragLeave += OnCanvasDragLeave;
        DragDrop += OnCanvasDragDrop;
        Deactivate += (_, _) => ScheduleHide();
        DpiChanged += (_, _) => RefreshDpi();
        FormClosing += (_, e) => { if (!AllowClose) { e.Cancel = true; StartCollapse(); } };
        _library.Changed += _libraryChangedHandler;
        Rebuild();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_resourcesDisposed)
        {
            _resourcesDisposed = true;
            _library.Changed -= _libraryChangedHandler;
            _hideTimer.Stop();
            _animationTimer.Stop();
            _dragEdgeTimer.Stop();
            _hideTimer.Dispose();
            _animationTimer.Dispose();
            _dragEdgeTimer.Dispose();
            DisposeCardSnapshots();
            _layeredSurface?.Dispose();
            _layeredSurface = null;
            _centerMenu.Dispose();
            _centerStringFormat.Dispose();
            _itemFont.Dispose();
            _pageFont.Dispose();
            _iconCache.Dispose();
            if (_centerImage is not null)
            {
                if (_centerAnimationHandler is not null) ImageAnimator.StopAnimate(_centerImage, _centerAnimationHandler);
                _centerArtwork?.Dispose();
            }
        }
        base.Dispose(disposing);
    }

    public void PrewarmIcons()
    {
        if (IsDisposed || _resourcesDisposed || _pageItems.Count == 0) return;
        _iconCache.Prefetch(_pageItems, DpiScale.Scale(44, DeviceDpi), OnBackgroundIconLoaded);
    }

    public void RefreshTheme()
    {
        _theme = AppTheme.Current;
        BackColor = _theme.PanelBackground;
        AppMenu.ApplyTheme(_centerMenu, _theme);
        if (_animating)
            CaptureCardSnapshots();
        if (Visible)
            RenderLayered();
    }

    public void RefreshDpi()
    {
        _cachedLabelDpi = 0;
        if (!Visible)
            ClientSize = WindowSurfaceSize;
        else
            Bounds = ExpandedBounds(_anchorCenter);
        PrewarmIcons();
        if (_animating)
            CaptureCardSnapshots();
        if (Visible)
            RenderLayered();
    }

    public void ShowExpanded(Point center)
    {
        CancelHide();
        _anchorCenter = center;
        _iconCache.DrainCompleted();
        PrewarmIcons();
        var targetBounds = ExpandedBounds(center);
        _animationTimer.Stop();
        if (!Visible)
        {
            _animationProgress = 0.0;
            Bounds = targetBounds;
            Show(_launcher);
        }
        else if (Bounds != targetBounds)
        {
            Bounds = targetBounds;
        }
        StartAnimation(expanding: true);
        RenderLayered();
    }

    public void Reposition(Point center)
    {
        _anchorCenter = center;
        if (!Visible) return;
        Bounds = ExpandedBounds(center);
    }

    public void ScheduleHide()
    {
        if (_contextMenuOpen || _dragStarted) return;
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    public void CancelHide() => _hideTimer.Stop();

    /// <summary>Collapses the panel immediately, playing the radial tuck-in animation.</summary>
    public void Collapse()
    {
        if (!Visible) return;
        CancelHide();
        StartCollapse();
    }

    public void SetContextMenuOpen(bool open)
    {
        _contextMenuOpen = open;
        if (open) CancelHide();
        else ScheduleHide();
    }

    public void AddGridModeMenuItem(ContextMenuStrip menu)
    {
        var item = new ToolStripMenuItem();
        void updateText() => item.Text = _gridDimension == 4 ? "切换回九宫格" : "扩展为 16 宫格";
        updateText();
        menu.Opening += (_, _) => updateText();
        item.Click += (_, _) => ToggleGridMode();
        menu.Items.Add(item);
    }

    private void ToggleGridMode()
    {
        var targetDimension = _gridDimension == 4 ? 3 : 4;
        _launcher.BeginInvoke(new Action(() => ApplyGridDimension(targetDimension)));
    }

    private void ApplyGridDimension(int dimension)
    {
        if (_gridDimension == dimension) return;
        var wasVisible = Visible;
        _gridDimension = dimension;
        _layoutSettings.SetDimension(dimension);
        _page = 0;
        _hoveredSlot = -1;
        _pressedSlot = -1;
        _badgeHovered = false;
        if (!wasVisible)
            ClientSize = WindowSurfaceSize;
        Rebuild();
        if (wasVisible)
        {
            Bounds = ExpandedBounds(_anchorCenter);
            ShowExpanded(_anchorCenter);
        }
    }

    private void StartCollapse()
    {
        if (!Visible || (_animating && !_expanding)) return;
        _hoveredSlot = -1;
        _pressedSlot = -1;
        _badgeHovered = false;
        StartAnimation(expanding: false);
    }

    private void StartAnimation(bool expanding)
    {
        _expanding = expanding;
        _animating = true;
        _animationStartProgress = _animationProgress;
        _animationClock.Restart();
        CaptureCardSnapshots();
        _animationTimer.Start();
    }

    private void AnimateStep(object? sender, EventArgs e)
    {
        var baseDuration = _expanding ? FlyoutAnimation.ExpandDurationMs : FlyoutAnimation.CollapseDurationMs;
        var remaining = _expanding ? (1.0 - _animationStartProgress) : _animationStartProgress;
        var effectiveDuration = Math.Max(40.0, baseDuration * remaining);
        var t = Math.Clamp(_animationClock.Elapsed.TotalMilliseconds / effectiveDuration, 0.0, 1.0);
        _animationProgress = _expanding
            ? _animationStartProgress + (1.0 - _animationStartProgress) * t
            : _animationStartProgress * (1.0 - t);

        RenderLayered();
        if (t < 1.0) return;

        _animationTimer.Stop();
        _animating = false;
        DisposeCardSnapshots();
        if (!_expanding)
        {
            _animationProgress = 0.0;
            Hide();
        }
        else
        {
            _animationProgress = 1.0;
            RenderLayered();
        }
    }

    private void Rebuild()
    {
        var maxPage = Math.Max(0, (_library.Items.Count - 1) / ItemsPerPage);
        _page = Math.Min(_page, maxPage);
        _pageItems = _library.Items.Skip(_page * ItemsPerPage).Take(ItemsPerPage).ToList();
        _iconCache.Prune(_library.Items);
        PrewarmIcons();
        if (_animating)
            CaptureCardSnapshots();
        if (Visible)
            RenderLayered();
    }

    private void OnBackgroundIconLoaded()
    {
        if (_resourcesDisposed || IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(ApplyLoadedIcons); }
        catch (InvalidOperationException) { }
    }

    private void ApplyLoadedIcons()
    {
        if (_resourcesDisposed || IsDisposed) return;
        if (!_iconCache.DrainCompleted()) return;
        if (_animating)
            CaptureCardSnapshots();
        if (Visible)
            RenderLayered();
    }

    private void CaptureCardSnapshots()
    {
        DisposeCardSnapshots();

        var dpi = DeviceDpi;
        var panelRect = PanelRect;
        var slotCount = _gridDimension * _gridDimension;
        var centerSlot = CenterSlot;
        var cornerRadius = DpiScale.Scale(16, dpi);
        var iconPixelSize = DpiScale.Scale(44, dpi);
        var baseLabelHeight = GetLabelHeight(dpi);

        _animSlotBitmaps = new Bitmap?[slotCount];
        for (var slot = 0; slot < slotCount; slot++)
        {
            var rect = FlyoutLayout.SlotBounds(panelRect, _gridDimension, slot, dpi);
            if (rect.Width < 2 || rect.Height < 2) continue;

            if (slot == centerSlot)
            {
                var centerBmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(centerBmp))
                {
                    ConfigureGraphics(g);
                    g.Clear(Color.Transparent);
                    DrawCenterTileContent(g, new Rectangle(0, 0, rect.Width, rect.Height), cornerRadius, dpi, hovered: false);
                }
                _animCenterBitmap = centerBmp;
                continue;
            }

            var item = ItemAtSlot(slot);
            if (item is not null)
            {
                var itemBmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(itemBmp))
                {
                    ConfigureGraphics(g);
                    g.Clear(Color.Transparent);
                    DrawItemTileContent(
                        g,
                        new Rectangle(0, 0, rect.Width, rect.Height),
                        item,
                        cornerRadius,
                        iconPixelSize,
                        baseLabelHeight,
                        dpi,
                        hovered: false,
                        pressed: false,
                        isDragTarget: false,
                        isDraggingSelf: false);
                }
                _animSlotBitmaps[slot] = itemBmp;
            }
            else if (_animEmptyBitmap is null)
            {
                var emptyBmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(emptyBmp))
                {
                    ConfigureGraphics(g);
                    g.Clear(Color.Transparent);
                    DrawEmptyTileContent(g, new Rectangle(0, 0, rect.Width, rect.Height), cornerRadius);
                }
                _animEmptyBitmap = emptyBmp;
            }
        }
    }

    private void DisposeCardSnapshots()
    {
        if (_animSlotBitmaps is not null)
        {
            foreach (var bmp in _animSlotBitmaps)
                bmp?.Dispose();
            _animSlotBitmaps = null;
        }
        _animEmptyBitmap?.Dispose();
        _animEmptyBitmap = null;
        _animCenterBitmap?.Dispose();
        _animCenterBitmap = null;
    }

    private int GetLabelHeight(int dpi)
    {
        if (_cachedLabelDpi == dpi && _cachedLabelHeight > 0)
            return _cachedLabelHeight;
        _cachedLabelDpi = dpi;
        _cachedLabelHeight = Math.Clamp(
            (int)Math.Ceiling(_itemFont.GetHeight(dpi > 0 ? dpi : DpiScale.BaseDpi)) + DpiScale.Scale(8, dpi),
            DpiScale.Scale(22, dpi),
            DpiScale.Scale(40, dpi));
        return _cachedLabelHeight;
    }

    private ShortcutItem? ItemAtSlot(int slot)
    {
        if (slot == CenterSlot || slot < 0) return null;
        var index = Array.IndexOf(ItemSlots, slot);
        return index >= 0 && index < _pageItems.Count ? _pageItems[index] : null;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Layered window commits all pixels via UpdateLayeredBitmap.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // Layered window commits all pixels via UpdateLayeredBitmap.
    }

    private void RenderLayered()
    {
        if (!IsHandleCreated || IsDisposed || !Visible || Width <= 0 || Height <= 0) return;

        if (_layeredSurface is null || _layeredSurface.Width != Width || _layeredSurface.Height != Height)
        {
            _layeredSurface?.Dispose();
            _layeredSurface = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        }

        using (var g = Graphics.FromImage(_layeredSurface))
        {
            ConfigureGraphics(g);
            g.Clear(Color.Transparent);

            var dpi = DeviceDpi;
            var panelRect = PanelRect;
            var slotCount = _gridDimension * _gridDimension;
            var centerSlot = CenterSlot;
            var centerRect = FlyoutLayout.SlotBounds(panelRect, _gridDimension, centerSlot, dpi);
            var maxPage = Math.Max(0, (_library.Items.Count - 1) / ItemsPerPage);

            if (_animating && _animSlotBitmaps is not null)
            {
                var (backdropRect, backdropAlpha) = FlyoutAnimation.EvaluateBackdrop(centerRect, panelRect, _animationProgress, _expanding);
                if (backdropAlpha > 0.01f && backdropRect.Width > 4f && backdropRect.Height > 4f)
                {
                    var panelRadius = DpiScale.ScaleF(20f, dpi);
                    DrawPanelBackdrop(g, backdropRect, panelRadius, backdropAlpha, dpi);
                }

                // Draw outer slots first and inner slots later so inner cards naturally layer over outer ones.
                var orderedSlots = Enumerable.Range(0, slotCount)
                    .Where(slot => slot != centerSlot)
                    .OrderByDescending(slot => FlyoutAnimation.SlotStaggerDelay(_gridDimension, slot));

                using var imgAttrs = new ImageAttributes();
                var colorMatrix = new ColorMatrix();
                foreach (var slot in orderedSlots)
                {
                    var targetRect = FlyoutLayout.SlotBounds(panelRect, _gridDimension, slot, dpi);
                    var cardBmp = _animSlotBitmaps[slot] ?? _animEmptyBitmap;
                    if (cardBmp is null || targetRect.Width < 2 || targetRect.Height < 2) continue;

                    var (pos, alpha) = FlyoutAnimation.EvaluateSlot(_gridDimension, slot, centerRect, targetRect, _animationProgress, _expanding);
                    if (alpha <= 0.01f) continue;

                    var dest = new Rectangle(
                        (int)Math.Round(pos.X),
                        (int)Math.Round(pos.Y),
                        targetRect.Width,
                        targetRect.Height);

                    if (alpha >= 0.99f)
                    {
                        g.DrawImage(cardBmp, dest);
                    }
                    else
                    {
                        colorMatrix.Matrix33 = alpha;
                        imgAttrs.SetColorMatrix(colorMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                        g.DrawImage(
                            cardBmp,
                            dest,
                            0,
                            0,
                            cardBmp.Width,
                            cardBmp.Height,
                            GraphicsUnit.Pixel,
                            imgAttrs);
                    }
                }

                if (_animationProgress > 0.55)
                {
                    var badgeAlpha = Math.Clamp((float)((_animationProgress - 0.55) / 0.45), 0f, 1f);
                    DrawPageBadge(g, panelRect, maxPage, dpi, badgeAlpha);
                }

                if (_animCenterBitmap is not null)
                {
                    var (_, centerAlpha) = FlyoutAnimation.EvaluateSlot(_gridDimension, centerSlot, centerRect, centerRect, _animationProgress, _expanding);
                    if (centerAlpha >= 0.99f)
                    {
                        g.DrawImage(_animCenterBitmap, centerRect);
                    }
                    else if (centerAlpha > 0.01f)
                    {
                        colorMatrix.Matrix33 = centerAlpha;
                        imgAttrs.SetColorMatrix(colorMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                        g.DrawImage(
                            _animCenterBitmap,
                            centerRect,
                            0,
                            0,
                            _animCenterBitmap.Width,
                            _animCenterBitmap.Height,
                            GraphicsUnit.Pixel,
                            imgAttrs);
                    }
                }
            }
            else
            {
                var panelRadius = DpiScale.ScaleF(20f, dpi);
                DrawPanelBackdrop(g, panelRect, panelRadius, 1f, dpi);

                var cornerRadius = DpiScale.Scale(16, dpi);
                var iconPixelSize = DpiScale.Scale(44, dpi);
                var baseLabelHeight = GetLabelHeight(dpi);

                for (var slot = 0; slot < slotCount; slot++)
                {
                    var rect = FlyoutLayout.SlotBounds(panelRect, _gridDimension, slot, dpi);
                    if (rect.Width < 2 || rect.Height < 2) continue;

                    if (slot == centerSlot)
                    {
                        DrawCenterTileContent(g, rect, cornerRadius, dpi, _hoveredSlot == slot);
                        continue;
                    }

                    var item = ItemAtSlot(slot);
                    if (item is not null)
                    {
                        DrawItemTileContent(
                            g,
                            rect,
                            item,
                            cornerRadius,
                            iconPixelSize,
                            baseLabelHeight,
                            dpi,
                            hovered: _hoveredSlot == slot,
                            pressed: _pressedSlot == slot,
                            isDragTarget: ReferenceEquals(item, _dragOverTarget),
                            isDraggingSelf: ReferenceEquals(item, _draggingItem));
                    }
                    else
                    {
                        DrawEmptyTileContent(g, rect, cornerRadius);
                    }
                }

                DrawPageBadge(g, panelRect, maxPage, dpi, 1f);
            }
        }

        DwmHelper.UpdateLayeredBitmap(Handle, _layeredSurface);
    }

    private void DrawPanelBackdrop(Graphics g, RectangleF rect, float radius, float alpha, int dpi)
    {
        var scale = dpi > 0 ? dpi / 96f : 1f;
        for (var layer = 4; layer >= 1; layer--)
        {
            var expand = layer * 1.4f * scale;
            var shadowRect = new RectangleF(
                rect.X - expand * 0.5f,
                rect.Y + layer * 1.1f * scale,
                rect.Width + expand,
                rect.Height + expand);
            var baseAlpha = _theme.IsDark ? 16 + (5 - layer) * 5 : 6 + (5 - layer) * 4;
            var layerAlpha = Math.Clamp((int)Math.Round(baseAlpha * alpha), 0, 255);
            if (layerAlpha <= 0) continue;
            using var shadowPath = RoundedRectangle(shadowRect, radius + expand * 0.45f);
            using var shadowBrush = new SolidBrush(Color.FromArgb(layerAlpha, 0, 0, 0));
            g.FillPath(shadowBrush, shadowPath);
        }

        var fillAlpha = Math.Clamp((int)Math.Round(250 * alpha), 0, 255);
        var borderAlpha = Math.Clamp((int)Math.Round(255 * alpha), 0, 255);
        using var panelPath = RoundedRectangle(rect, radius);
        using (var bgBrush = new SolidBrush(Color.FromArgb(fillAlpha, _theme.PanelBackground)))
            g.FillPath(bgBrush, panelPath);
        using (var borderPen = new Pen(Color.FromArgb(borderAlpha, _theme.PanelBorder), 1f))
            g.DrawPath(borderPen, panelPath);
    }

    private void DrawCenterTileContent(Graphics g, Rectangle rect, int cornerRadius, int dpi, bool hovered)
    {
        using var tilePath = RoundedRectangle(rect, cornerRadius);
        var bg = hovered ? _theme.CenterTileHoverBackground : _theme.CenterTileBackground;
        using (var bgBrush = new SolidBrush(bg))
            g.FillPath(bgBrush, tilePath);
        using (var borderPen = new Pen(_theme.CenterTileBorder, 1f))
            g.DrawPath(borderPen, tilePath);

        var inset = DpiScale.Scale(4, dpi);
        var artRect = Rectangle.Inflate(rect, -inset, -inset);
        if (artRect.Width > 2 && artRect.Height > 2 && _centerImage is not null)
        {
            ImageAnimator.UpdateFrames(_centerImage);
            using var clipPath = RoundedRectangle(artRect, DpiScale.Scale(12, dpi));
            var state = g.Save();
            g.SetClip(clipPath);
            ArtworkRenderer.DrawContained(g, _centerImage, artRect);
            g.Restore(state);
        }
    }

    private void DrawItemTileContent(
        Graphics g,
        Rectangle rect,
        ShortcutItem item,
        int cornerRadius,
        int iconPixelSize,
        int baseLabelHeight,
        int dpi,
        bool hovered,
        bool pressed,
        bool isDragTarget,
        bool isDraggingSelf)
    {
        using var tilePath = RoundedRectangle(rect, cornerRadius);
        var bg = pressed
            ? _theme.TilePressedBackground
            : hovered
                ? _theme.TileHoverBackground
                : _theme.TileBackground;
        using (var bgBrush = new SolidBrush(bg))
            g.FillPath(bgBrush, tilePath);

        if (isDragTarget)
        {
            using var targetFill = new SolidBrush(_theme.DragTargetFill);
            g.FillPath(targetFill, tilePath);
            using var targetPen = new Pen(_theme.DragTargetBorder, Math.Max(1.5f, DpiScale.ScaleF(2f, dpi)));
            g.DrawPath(targetPen, tilePath);
        }
        else
        {
            using var borderPen = new Pen(_theme.TileBorder, 1f);
            g.DrawPath(borderPen, tilePath);
        }

        var labelHeight = Math.Min(baseLabelHeight, Math.Max(DpiScale.Scale(22, dpi), rect.Height / 2));
        var labelBottomPad = DpiScale.Scale(5, dpi);
        var labelSidePad = DpiScale.Scale(4, dpi);
        var labelRect = new RectangleF(
            rect.Left + labelSidePad,
            Math.Max(rect.Top, rect.Bottom - labelHeight - labelBottomPad),
            Math.Max(1, rect.Width - labelSidePad * 2),
            labelHeight);

        var availableIconHeight = Math.Max(16, (int)labelRect.Top - rect.Top - DpiScale.Scale(8, dpi));
        var iconDrawSize = Math.Clamp(
            Math.Min(iconPixelSize, Math.Min(rect.Width - DpiScale.Scale(16, dpi), availableIconHeight)),
            16,
            iconPixelSize);
        var iconRect = new Rectangle(
            rect.Left + (rect.Width - iconDrawSize) / 2,
            rect.Top + Math.Max(DpiScale.Scale(4, dpi), ((int)labelRect.Top - rect.Top - iconDrawSize) / 2),
            iconDrawSize,
            iconDrawSize);

        var iconBitmap = _iconCache.TryGetCached(item, iconPixelSize);
        if (iconBitmap is not null)
        {
            ArtworkRenderer.DrawContained(g, iconBitmap, iconRect);
        }
        else
        {
            using var placeholderPath = RoundedRectangle(iconRect, DpiScale.Scale(10, dpi));
            using var placeholderBrush = new SolidBrush(Color.FromArgb(40, _theme.TextSecondary));
            g.FillPath(placeholderBrush, placeholderPath);
            _iconCache.Prefetch(new[] { item }, iconPixelSize, OnBackgroundIconLoaded);
        }

        using (var textBrush = new SolidBrush(_theme.TextPrimary))
            g.DrawString(item.Name, _itemFont, textBrush, labelRect, _centerStringFormat);

        if (isDraggingSelf)
        {
            using var dragVeil = new SolidBrush(Color.FromArgb(120, _theme.PanelBackground));
            g.FillPath(dragVeil, tilePath);
        }
    }

    private void DrawEmptyTileContent(Graphics g, Rectangle rect, int cornerRadius)
    {
        using var tilePath = RoundedRectangle(rect, cornerRadius);
        using (var bgBrush = new SolidBrush(_theme.EmptyTileBackground))
            g.FillPath(bgBrush, tilePath);
        using (var borderPen = new Pen(_theme.EmptyTileBorder, 1f))
            g.DrawPath(borderPen, tilePath);
    }

    private void DrawPageBadge(Graphics g, Rectangle panelRect, int maxPage, int dpi, float alpha)
    {
        if (panelRect.Width <= DpiScale.Scale(200, dpi) || panelRect.Height <= DpiScale.Scale(200, dpi))
            return;

        var badgeRect = FlyoutLayout.PageBadgeBounds(panelRect, dpi);
        var bgAlpha = Math.Clamp((int)Math.Round((_badgeHovered ? 185 : 138) * alpha), 0, 255);
        var borderAlpha = Math.Clamp((int)Math.Round((_badgeHovered ? 155 : 105) * alpha), 0, 255);
        var textAlpha = Math.Clamp((int)Math.Round(220 * alpha), 0, 255);
        if (bgAlpha <= 0 && textAlpha <= 0) return;

        using var badgePath = RoundedRectangle(badgeRect, badgeRect.Height / 2f);
        using (var badgeBrush = new SolidBrush(Color.FromArgb(bgAlpha, _theme.BadgeBackground)))
            g.FillPath(badgeBrush, badgePath);
        using (var badgePen = new Pen(Color.FromArgb(borderAlpha, _theme.BadgeBorder), 1f))
            g.DrawPath(badgePen, badgePath);
        using (var textBrush = new SolidBrush(Color.FromArgb(textAlpha, _theme.BadgeText)))
            g.DrawString($"{_page + 1} / {maxPage + 1}", _pageFont, textBrush, badgeRect, _centerStringFormat);
    }

    private void OnCanvasMouseLeave(object? sender, EventArgs e)
    {
        if (_hoveredSlot != -1 || _pressedSlot != -1 || _badgeHovered)
        {
            _hoveredSlot = -1;
            _pressedSlot = -1;
            _badgeHovered = false;
            if (Visible) RenderLayered();
        }
        Cursor = Cursors.Default;
        ScheduleHide();
    }

    private void OnCanvasMouseMove(object? sender, MouseEventArgs e)
    {
        CancelHide();
        var dpi = DeviceDpi;
        var slot = FlyoutLayout.HitTestSlot(PanelRect, _gridDimension, e.Location, dpi);
        var item = ItemAtSlot(slot);
        var newHover = slot == CenterSlot || item is not null ? slot : -1;
        var maxPage = Math.Max(0, (_library.Items.Count - 1) / ItemsPerPage);
        var onMultiPageBadge = maxPage > 0 && FlyoutLayout.PageBadgeBounds(PanelRect, dpi).Contains(e.Location);

        if (newHover != _hoveredSlot || onMultiPageBadge != _badgeHovered)
        {
            _hoveredSlot = newHover;
            _badgeHovered = onMultiPageBadge;
            if (Visible && !_animating) RenderLayered();
        }

        Cursor = item is not null || onMultiPageBadge ? Cursors.Hand : Cursors.Default;

        if (_dragCandidate is not null && !_dragStarted && (e.Button & MouseButtons.Left) != 0)
        {
            var dragSize = SystemInformation.DragSize;
            if (Math.Abs(Cursor.Position.X - _dragStartScreen.X) >= dragSize.Width / 2 ||
                Math.Abs(Cursor.Position.Y - _dragStartScreen.Y) >= dragSize.Height / 2)
            {
                StartItemDrag(_dragCandidate);
            }
        }
    }

    private void OnCanvasMouseDown(object? sender, MouseEventArgs e)
    {
        CancelHide();
        var dpi = DeviceDpi;
        var panelRect = PanelRect;
        var badgeRect = FlyoutLayout.PageBadgeBounds(panelRect, dpi);
        var maxPage = Math.Max(0, (_library.Items.Count - 1) / ItemsPerPage);
        if (e.Button == MouseButtons.Left && maxPage > 0 && badgeRect.Contains(e.Location))
        {
            var next = e.Location.X < badgeRect.Left + badgeRect.Width / 2
                ? Math.Max(0, _page - 1)
                : Math.Min(maxPage, _page + 1);
            if (next != _page)
            {
                _page = next;
                _hoveredSlot = -1;
                Rebuild();
            }
            return;
        }

        var slot = FlyoutLayout.HitTestSlot(panelRect, _gridDimension, e.Location, dpi);
        if (slot < 0) return;

        if (slot == CenterSlot)
        {
            if (e.Button == MouseButtons.Left)
                _launcher.BeginExternalMove(Cursor.Position);
            else if (e.Button == MouseButtons.Right)
                _centerMenu.Show(Cursor.Position);
            return;
        }

        var item = ItemAtSlot(slot);
        if (item is null) return;

        if (e.Button == MouseButtons.Left)
        {
            _dragCandidate = item;
            _pressedSlot = slot;
            _dragStartScreen = Cursor.Position;
            _dragStarted = false;
            if (Visible && !_animating) RenderLayered();
        }
        else if (e.Button == MouseButtons.Right)
        {
            if (_contextMenuOpen) return;
            var extended = (ModifierKeys & Keys.Shift) != 0;
            var position = Cursor.Position;
            SetContextMenuOpen(true);
            BeginInvoke(new Action(() => ShowItemContextMenu(item, position, extended)));
        }
    }

    private void OnCanvasMouseUp(object? sender, MouseEventArgs e)
    {
        var pressed = _pressedSlot;
        var candidate = _dragCandidate;
        var hadPressed = _pressedSlot != -1;
        _pressedSlot = -1;
        _dragCandidate = null;
        if (hadPressed && Visible && !_animating) RenderLayered();

        if (!InputRules.ShouldLaunch(e.Button) || _dragStarted || candidate is null)
            return;

        if (_suppressNextLaunch)
        {
            _suppressNextLaunch = false;
            return;
        }

        var releaseSlot = FlyoutLayout.HitTestSlot(PanelRect, _gridDimension, e.Location, DeviceDpi);
        if (releaseSlot == pressed)
            Launch(candidate);
    }

    private void OnCanvasKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Collapse();
            return;
        }

        if ((e.KeyCode == Keys.Apps || (e.KeyCode == Keys.F10 && e.Shift)) && !_contextMenuOpen && _hoveredSlot >= 0)
        {
            var item = ItemAtSlot(_hoveredSlot);
            if (item is null) return;
            e.Handled = true;
            var slotRect = FlyoutLayout.SlotBounds(PanelRect, _gridDimension, _hoveredSlot, DeviceDpi);
            var screenPos = PointToScreen(new Point(slotRect.Left + slotRect.Width / 2, slotRect.Top + slotRect.Height / 2));
            var extended = (ModifierKeys & Keys.Shift) != 0;
            SetContextMenuOpen(true);
            BeginInvoke(new Action(() => ShowItemContextMenu(item, screenPos, extended)));
        }
    }

    private void OnCanvasDragEnter(object? sender, DragEventArgs e) => UpdateCanvasDrag(e);
    private void OnCanvasDragOver(object? sender, DragEventArgs e) => UpdateCanvasDrag(e);

    private void OnCanvasDragLeave(object? sender, EventArgs e)
    {
        if (_dragOverTarget is not null)
        {
            _dragOverTarget = null;
            if (Visible) RenderLayered();
        }
    }

    private void OnCanvasDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(InternalDragFormat) != true) return;
        var target = FindDropTarget(e.X, e.Y);
        if (target is not null && !ReferenceEquals(target, _draggingItem))
        {
            _internalDropCompleted = true;
            _pendingDropTarget = target;
            e.Effect = DragDropEffects.Move;
        }
        else
        {
            e.Effect = DragDropEffects.None;
        }

        if (_dragOverTarget is not null)
        {
            _dragOverTarget = null;
            if (Visible) RenderLayered();
        }
    }

    private void UpdateCanvasDrag(DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(InternalDragFormat) != true)
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        var target = FindDropTarget(e.X, e.Y);
        if (target is not null && !ReferenceEquals(target, _draggingItem))
        {
            e.Effect = DragDropEffects.Move;
            if (!ReferenceEquals(_dragOverTarget, target))
            {
                _dragOverTarget = target;
                if (Visible) RenderLayered();
            }
        }
        else
        {
            e.Effect = DragDropEffects.None;
            if (_dragOverTarget is not null)
            {
                _dragOverTarget = null;
                if (Visible) RenderLayered();
            }
        }
    }

    private ShortcutItem? FindDropTarget(int screenX, int screenY)
    {
        var clientPoint = PointToClient(new Point(screenX, screenY));
        var slot = FlyoutLayout.HitTestSlot(PanelRect, _gridDimension, clientPoint, DeviceDpi);
        return ItemAtSlot(slot);
    }

    private void StartItemDrag(ShortcutItem item)
    {
        _dragStarted = true;
        _dragCancelled = false;
        _internalDropCompleted = false;
        _pendingDropTarget = null;
        _draggingItem = item;
        _dragOverTarget = null;
        _pressedSlot = -1;
        _suppressNextLaunch = true;
        CancelHide();
        if (Visible) RenderLayered();

        var data = new DataObject();
        data.SetData(InternalDragFormat, item.Name);
        _edgePageArmed = true;
        _dragEdgeTimer.Start();

        void onQueryContinueDrag(object? _, QueryContinueDragEventArgs e)
        {
            if (e.EscapePressed || e.Action == DragAction.Cancel)
                _dragCancelled = true;
        }

        QueryContinueDrag += onQueryContinueDrag;
        try
        {
            DoDragDrop(data, DragDropEffects.Move);
        }
        finally
        {
            QueryContinueDrag -= onQueryContinueDrag;
            _dragEdgeTimer.Stop();
            _draggingItem = null;
            _dragOverTarget = null;
            if (Visible) RenderLayered();
        }

        if (_internalDropCompleted && _pendingDropTarget is not null)
            _library.Swap(item, _pendingDropTarget);
        else if (!_dragCancelled && _edgePageArmed &&
                 DragNavigation.Decide(PanelScreenBounds, Cursor.Position, _page, Math.Max(0, (_library.Items.Count - 1) / ItemsPerPage)) == DragEdgeAction.Remove)
            ReturnToDesktop(item);

        _dragCandidate = null;
        _dragStarted = false;
        BeginInvoke(() => _suppressNextLaunch = false);
        ScheduleHide();
    }

    private void CheckDragEdge()
    {
        if (!_dragStarted) return;
        var maxPage = Math.Max(0, (_library.Items.Count - 1) / ItemsPerPage);
        var action = DragNavigation.Decide(PanelScreenBounds, Cursor.Position, _page, maxPage);
        if (action == DragEdgeAction.None)
        {
            _edgePageArmed = true;
            return;
        }
        if (!_edgePageArmed) return;
        if (action == DragEdgeAction.PreviousPage)
        {
            _page--;
            _edgePageArmed = false;
            Rebuild();
        }
        else if (action == DragEdgeAction.NextPage)
        {
            _page++;
            _edgePageArmed = false;
            Rebuild();
        }
    }

    private void ReturnToDesktop(ShortcutItem item)
    {
        try
        {
            if (!item.IsShellItem && !File.Exists(item.Path) && !Directory.Exists(item.Path))
                _library.CompleteExternalMove(item);
            else
                _library.Restore(item);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法返回桌面：{ex.Message}", "Wine Cabinet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowItemContextMenu(ShortcutItem item, Point position, bool extended)
    {
        var fallbackShown = false;
        try
        {
            if (IsDisposed || !_library.Items.Contains(item)) return;
            ShellContextMenu shell;
            try { shell = ShellContextMenu.Create(item.Path, Handle, extended); }
            catch (Exception ex)
            {
                ShowFallbackItemMenu(item, position, ex.Message);
                fallbackShown = true;
                return;
            }
            using (shell)
            {
                switch (shell.Show(Handle, position, item.OriginalPath is null && !item.IsShellItem ? "从图标面板移除" : "恢复到桌面"))
                {
                    case ItemMenuAction.Restore: Restore(item); break;
                    case ItemMenuAction.MoveEarlier: _library.Reorder(item, -1); break;
                    case ItemMenuAction.MoveLater: _library.Reorder(item, 1); break;
                    case ItemMenuAction.Opened: _library.RecordLaunch(item, ItemsPerPage); StartCollapse(); break;
                    case ItemMenuAction.Rename:
                        var name = item.IsShellItem ? item.Name : Path.GetFileName(item.Path);
                        var renamed = RenameItemDialog.Show(this, name, item.IsShellItem || Directory.Exists(item.Path));
                        if (renamed is not null)
                            _library.UpdateShellRename(item, shell.Rename(Handle, renamed), item.IsShellItem ? renamed : null);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"无法执行此项目的操作：{ex.Message}", "Wine Cabinet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { if (!IsDisposed && !fallbackShown) SetContextMenuOpen(false); }
    }

    private void ShowFallbackItemMenu(ShortcutItem item, Point position, string reason)
    {
        var menu = AppMenu.Create();
        menu.Items.Add("Windows 菜单暂不可用")!.Enabled = false;
        menu.Items.Add("查看原因", null, (_, _) => MessageBox.Show(this, reason, "Wine Cabinet", MessageBoxButtons.OK, MessageBoxIcon.Information));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("打开", null, (_, _) => Launch(item));
        if (CanRunElevated(item)) menu.Items.Add("以管理员身份运行", null, (_, _) => RunElevated(item));
        if (!item.IsShellItem) menu.Items.Add("打开所在位置", null, (_, _) => OpenContainingFolder(item));
        menu.Items.Add("向前移动", null, (_, _) => _library.Reorder(item, -1));
        menu.Items.Add("向后移动", null, (_, _) => _library.Reorder(item, 1));
        menu.Items.Add(item.OriginalPath is null && !item.IsShellItem ? "从图标面板移除" : "恢复到桌面", null, (_, _) => Restore(item));
        if (!item.IsShellItem) menu.Items.Add("属性", null, (_, _) => ShellActions.ShowProperties(item.Path, Handle));
        menu.Opening += (_, _) => SetContextMenuOpen(true);
        menu.Closed += (_, _) =>
        {
            SetContextMenuOpen(false);
            BeginInvoke(new Action(menu.Dispose));
        };
        menu.Show(position);
        SetContextMenuOpen(true);
    }

    private void OnMouseWheel(object? sender, MouseEventArgs e)
    {
        ChangePageByWheel(e.Delta);
    }

    private void ChangePageByWheel(int delta)
    {
        var maxPage = Math.Max(0, (_library.Items.Count - 1) / ItemsPerPage);
        var next = Math.Clamp(_page + (delta < 0 ? 1 : -1), 0, maxPage);
        if (next == _page) return;
        _page = next;
        _hoveredSlot = -1;
        Rebuild();
    }

    private void InvalidateCenterImage()
    {
        if (_centerImage is not null) ImageAnimator.UpdateFrames(_centerImage);
        if (!IsDisposed && IsHandleCreated && Visible && !_animating)
            RenderLayered();
    }

    private static string GetExplorerPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    private void Launch(ShortcutItem item)
    {
        try
        {
            if (item.IsShellItem)
            {
                var startInfo = new ProcessStartInfo(GetExplorerPath()) { UseShellExecute = false };
                startInfo.ArgumentList.Add($"shell:{item.Path}");
                Process.Start(startInfo);
            }
            else
            {
                Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
            }
            _library.RecordLaunch(item, ItemsPerPage);
            StartCollapse();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // User cancelled elevation prompt.
        }
        catch (Exception ex) { MessageBox.Show(this, $"无法打开：{ex.Message}", "Wine Cabinet", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void Restore(ShortcutItem item)
    {
        try { MessageBox.Show(this, _library.Restore(item), "Wine Cabinet", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        catch (Exception ex) { MessageBox.Show(this, $"恢复失败：{ex.Message}", "Wine Cabinet", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private static void OpenContainingFolder(ShortcutItem item)
    {
        try
        {
            var path = item.Path;
            var startInfo = new ProcessStartInfo(GetExplorerPath()) { UseShellExecute = false };
            if (Directory.Exists(path))
            {
                startInfo.ArgumentList.Add(path);
            }
            else
            {
                startInfo.ArgumentList.Add("/select,");
                startInfo.ArgumentList.Add(path);
            }
            Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开所在位置：{ex.Message}", "Wine Cabinet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static bool CanRunElevated(ShortcutItem item)
    {
        if (item.IsShellItem) return false;
        var extension = System.IO.Path.GetExtension(item.Path);
        return extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase);
    }

    private static void RunElevated(ShortcutItem item)
    {
        try { Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true, Verb = "runas" }); }
        catch (Exception ex) when (ex is not System.ComponentModel.Win32Exception { NativeErrorCode: 1223 })
        { MessageBox.Show($"无法以管理员身份运行：{ex.Message}", "Wine Cabinet", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private ContextMenuStrip CreateCenterMenu()
    {
        var menu = AppMenu.Create();
        menu.Opening += (_, _) => SetContextMenuOpen(true);
        menu.Closed += (_, _) => SetContextMenuOpen(false);
        AddGridModeMenuItem(menu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit Wine Cabinet", null, (_, _) => _launcher.ExitApplication());
        return menu;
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

    private Rectangle ExpandedBounds(Point center)
    {
        var size = CurrentExpandedSize;
        var anchor = CurrentAnchorOffset;
        var margin = DpiScale.Scale(8, DeviceDpi);
        var shadow = ShadowMargin;
        var area = Screen.FromPoint(center).WorkingArea;
        var desired = new Rectangle(center.X - anchor, center.Y - anchor, size.Width, size.Height);
        var minX = area.Left + margin;
        var maxX = Math.Max(minX, area.Right - desired.Width - margin);
        var minY = area.Top + margin;
        var maxY = Math.Max(minY, area.Bottom - desired.Height - margin);
        desired.X = Math.Clamp(desired.X, minX, maxX);
        desired.Y = Math.Clamp(desired.Y, minY, maxY);
        return new Rectangle(
            desired.X - shadow,
            desired.Y - shadow,
            desired.Width + shadow * 2,
            desired.Height + shadow * 2);
    }

    private static Font CreateUiFont(float sizePt)
    {
        try
        {
            return new Font("Microsoft YaHei UI", sizePt, FontStyle.Regular);
        }
        catch
        {
            return new Font(SystemFonts.MessageBoxFont?.FontFamily ?? FontFamily.GenericSansSerif, sizePt, FontStyle.Regular);
        }
    }

    private static void ConfigureGraphics(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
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
}
