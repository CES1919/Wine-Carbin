using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WineCabinet;

internal static class ShellIconProvider
{
    private static readonly Guid ShellItemImageFactoryGuid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    public static Bitmap GetIcon(ShortcutItem item, int pixelSize)
    {
        var size = Math.Clamp(pixelSize, 16, 256);

        var shellBitmap = TryGetShellItemBitmap(item.Path, size);
        if (shellBitmap is not null)
            return shellBitmap;

        if (item.IsShellItem)
        {
            var legacyShell = ShellDropHelper.GetIcon(item.Path);
            if (legacyShell is Bitmap legacyBitmap)
                return legacyBitmap;
            if (legacyShell is not null)
            {
                using (legacyShell)
                    return ResizeToBitmap(legacyShell, size);
            }
        }

        if (!item.IsShellItem)
        {
            try
            {
                using var associated = Icon.ExtractAssociatedIcon(item.Path);
                if (associated is not null)
                    return associated.ToBitmap();
            }
            catch { }
        }

        return CreateFallbackBitmap(size);
    }

    internal static Bitmap? TryGetShellItemBitmap(string parsingName, int pixelSize)
    {
        if (string.IsNullOrWhiteSpace(parsingName)) return null;

        IShellItemImageFactory? factory = null;
        var hBitmap = IntPtr.Zero;
        try
        {
            var iid = ShellItemImageFactoryGuid;
            var hr = SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out factory);
            if (hr < 0 || factory is null) return null;

            var requested = new NativeSize { Width = pixelSize, Height = pixelSize };
            // Prefer crisp Shell icons (SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK) so shortcuts, folders, and
            // namespace items stay sharp at every DPI.
            hr = factory.GetImage(requested, Siigbf.IconOnly | Siigbf.BiggerSizeOk, out hBitmap);
            if (hr < 0 || hBitmap == IntPtr.Zero)
                hr = factory.GetImage(requested, Siigbf.ResizeToFit, out hBitmap);
            if (hr < 0 || hBitmap == IntPtr.Zero)
                return null;

            return ConvertHBitmapWithAlpha(hBitmap);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    private static Bitmap? ConvertHBitmapWithAlpha(IntPtr hBitmap)
    {
        if (GetObject(hBitmap, Marshal.SizeOf<NativeBitmap>(), out var info) == 0 ||
            info.Width <= 0 || info.Height <= 0)
            return null;

        var width = info.Width;
        var height = info.Height;
        var header = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            Width = width,
            Height = -height, // Top-down DIB
            Planes = 1,
            BitCount = 32,
            Compression = 0 // BI_RGB
        };

        var pixels = new byte[checked(width * height * 4)];
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;
        try
        {
            var lines = GetDIBits(screenDc, hBitmap, 0, (uint)height, pixels, ref header, 0);
            if (lines == 0) return null;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }

        // Some legacy 24-bit icon sources return zeroed alpha bytes; fall back when no alpha channel exists.
        var hasAlpha = false;
        var hasColor = false;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] != 0)
            {
                hasAlpha = true;
                break;
            }
            if ((pixels[i] | pixels[i + 1] | pixels[i + 2]) != 0)
                hasColor = true;
        }

        if (!hasAlpha && hasColor)
            return null;

        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var rowBytes = width * 4;
            if (data.Stride == rowBytes)
            {
                Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            }
            else
            {
                for (var y = 0; y < height; y++)
                    Marshal.Copy(pixels, y * rowBytes, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return bitmap;
    }

    private static Bitmap ResizeToBitmap(Image source, int size)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        ArtworkRenderer.DrawContained(g, source, new Rectangle(0, 0, size, size));
        return bitmap;
    }

    private static Bitmap CreateFallbackBitmap(int size)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var inset = Math.Max(2f, size * 0.06f);
        var rect = new RectangleF(inset, inset, size - inset * 2, size - inset * 2);
        using var brush = new LinearGradientBrush(rect, Color.FromArgb(0, 122, 255), Color.FromArgb(90, 200, 250), 45f);
        g.FillEllipse(brush, rect);
        return bitmap;
    }

    [Flags]
    private enum Siigbf : uint
    {
        ResizeToFit = 0x00,
        BiggerSizeOk = 0x01,
        IconOnly = 0x04
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, Siigbf flags, out IntPtr hBitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string path,
        IntPtr bindContext,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? factory);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr handle, int size, out NativeBitmap bitmap);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        IntPtr hdc,
        IntPtr hBitmap,
        uint start,
        uint lines,
        [Out] byte[] bits,
        ref BitmapInfoHeader info,
        uint usage);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
}

internal sealed class ShellIconCache : IDisposable
{
    private const int MaxEntries = 256;
    private readonly Dictionary<IconCacheKey, LinkedListNode<CacheEntry>> _entries = new();
    private readonly LinkedList<CacheEntry> _lru = new();
    private readonly HashSet<IconCacheKey> _inFlight = new();
    private readonly BlockingCollection<LoadRequest> _pending = new();
    private readonly ConcurrentQueue<(IconCacheKey Key, Bitmap Bitmap)> _completed = new();
    private Thread? _worker;
    private volatile bool _disposed;
    private volatile Action? _onIconsReady;

    public Bitmap? TryGetCached(ShortcutItem item, int pixelSize)
    {
        if (_disposed) return null;
        DrainCompleted();

        var key = BuildKey(item, pixelSize);
        if (_entries.TryGetValue(key, out var node))
        {
            _lru.Remove(node);
            _lru.AddFirst(node);
            return node.Value.Bitmap;
        }
        return null;
    }

    public Bitmap GetOrLoad(ShortcutItem item, int pixelSize)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var key = BuildKey(item, pixelSize);
        if (_entries.TryGetValue(key, out var node))
        {
            _lru.Remove(node);
            _lru.AddFirst(node);
            return node.Value.Bitmap;
        }

        var bitmap = ShellIconProvider.GetIcon(item, pixelSize);
        InsertEntry(key, bitmap);
        return bitmap;
    }

    public void Prefetch(IEnumerable<ShortcutItem> items, int pixelSize, Action? onReady = null)
    {
        if (_disposed) return;
        if (onReady is not null)
            _onIconsReady = onReady;

        DrainCompleted();

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Path)) continue;
            var key = BuildKey(item, pixelSize);
            if (_entries.ContainsKey(key) || !_inFlight.Add(key))
                continue;

            EnsureWorkerStarted();
            try
            {
                _pending.Add(new LoadRequest(key, item.Path, item.IsShellItem, pixelSize));
            }
            catch (InvalidOperationException)
            {
                _inFlight.Remove(key);
                break;
            }
        }
    }

    public bool DrainCompleted()
    {
        if (_disposed)
        {
            while (_completed.TryDequeue(out var discarded))
                discarded.Bitmap.Dispose();
            return false;
        }

        var added = false;
        while (_completed.TryDequeue(out var result))
        {
            _inFlight.Remove(result.Key);
            if (_disposed)
            {
                result.Bitmap.Dispose();
                continue;
            }
            InsertEntry(result.Key, result.Bitmap);
            added = true;
        }
        return added;
    }

    public void Prune(IEnumerable<ShortcutItem> activeItems)
    {
        if (_disposed) return;
        DrainCompleted();

        var activePaths = activeItems.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stale = _entries.Keys.Where(k => !activePaths.Contains(k.Path)).ToArray();
        foreach (var key in stale)
        {
            if (!_entries.Remove(key, out var node)) continue;
            _lru.Remove(node);
            node.Value.Bitmap.Dispose();
        }
    }

    public void Clear()
    {
        foreach (var entry in _lru)
            entry.Bitmap.Dispose();
        _lru.Clear();
        _entries.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _onIconsReady = null;
        try { _pending.CompleteAdding(); } catch (ObjectDisposedException) { }
        while (_completed.TryDequeue(out var leftover))
            leftover.Bitmap.Dispose();
        _inFlight.Clear();
        Clear();
        if (_worker is null)
            _pending.Dispose();
    }

    private void InsertEntry(IconCacheKey key, Bitmap bitmap)
    {
        if (_entries.TryGetValue(key, out var existing))
        {
            _lru.Remove(existing);
            existing.Value.Bitmap.Dispose();
            _entries.Remove(key);
        }

        var created = new LinkedListNode<CacheEntry>(new CacheEntry(key, bitmap));
        _lru.AddFirst(created);
        _entries.Add(key, created);

        while (_entries.Count > MaxEntries && _lru.Last is { } oldest)
        {
            _lru.RemoveLast();
            _entries.Remove(oldest.Value.Key);
            oldest.Value.Bitmap.Dispose();
        }
    }

    private void EnsureWorkerStarted()
    {
        if (_worker is not null || _disposed) return;
        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "WineCabinet.IconLoader"
        };
        _worker.SetApartmentState(ApartmentState.STA);
        _worker.Start();
    }

    private void WorkerLoop()
    {
        try
        {
            foreach (var request in _pending.GetConsumingEnumerable())
            {
                if (_disposed) break;
                var tempItem = new ShortcutItem { Path = request.Path, IsShellItem = request.IsShellItem };
                var bitmap = ShellIconProvider.GetIcon(tempItem, request.PixelSize);
                if (_disposed)
                {
                    bitmap.Dispose();
                    break;
                }
                _completed.Enqueue((request.Key, bitmap));
                _onIconsReady?.Invoke();
            }
        }
        catch (InvalidOperationException) { }
        finally
        {
            while (_completed.TryDequeue(out var leftover))
                leftover.Bitmap.Dispose();
            _pending.Dispose();
        }
    }

    private static IconCacheKey BuildKey(ShortcutItem item, int pixelSize) =>
        new(item.Path.ToUpperInvariant(), item.IsShellItem, pixelSize);

    private readonly record struct IconCacheKey(string Path, bool IsShellItem, int PixelSize);
    private readonly record struct LoadRequest(IconCacheKey Key, string Path, bool IsShellItem, int PixelSize);
    private readonly record struct CacheEntry(IconCacheKey Key, Bitmap Bitmap);
}
