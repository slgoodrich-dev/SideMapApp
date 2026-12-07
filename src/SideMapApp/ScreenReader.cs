using System.Runtime.InteropServices;

namespace SideMapApp;

/// <summary>
/// Copies a small rectangle of the screen with GDI, the same way the strip test read it (BitBlt with SRCCOPY and
/// CAPTUREBLT, as the Python mss library does). That test showed the game stays on its fast display path.
/// </summary>
public sealed class ScreenReader : IDisposable
{
    readonly int width, height;
    readonly IntPtr screenDc, memoryDc, bitmap, oldObject;
    readonly byte[] pixels;
    BITMAPINFOHEADER header;

    public ScreenReader(int width, int height)
    {
        this.width = width;
        this.height = height;
        screenDc = GetDC(IntPtr.Zero);
        memoryDc = CreateCompatibleDC(screenDc);
        bitmap = CreateCompatibleBitmap(screenDc, width, height);
        oldObject = SelectObject(memoryDc, bitmap);
        pixels = new byte[width * height * 4];
        header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // negative: rows come top-down
            biPlanes = 1,
            biBitCount = 32,
        };
    }

    /// <summary>The rectangle at physical screen position (x, y), as top-down BGRA pixels.</summary>
    public byte[] Read(int x, int y)
    {
        if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, x, y, SRCCOPY | CAPTUREBLT))
            throw new InvalidOperationException("BitBlt failed: " + Marshal.GetLastWin32Error());
        GetDIBits(memoryDc, bitmap, 0, (uint)height, pixels, ref header, 0);
        return pixels;
    }

    public void Dispose()
    {
        SelectObject(memoryDc, oldObject);
        DeleteObject(bitmap);
        DeleteDC(memoryDc);
        ReleaseDC(IntPtr.Zero, screenDc);
    }

    const uint SRCCOPY = 0x00CC0020;
    const uint CAPTUREBLT = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)]
    static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")]
    static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER info, uint usage);
}

/// <summary>
/// Reads the strip thirty times a second on a background thread, three reads to each of the addon's updates so none is
/// missed, and reports each result, an update read already left out. With no good read for 2
/// seconds it starts over with a fresh hold on the screen: one taken before the game started can go on reading
/// nothing after it does.
/// </summary>
public sealed class StripWatcher : IDisposable
{
    static readonly TimeSpan Fresh = TimeSpan.FromSeconds(2);
    readonly CancellationTokenSource stop = new();
    public event Action<(StripState? State, StripError Error, int Version)>? Updated;

    /// <param name="x">Physical x of the game screen's top left corner, where the strip sits.</param>
    /// <param name="y">Physical y of the same corner.</param>
    public void Start(int x, int y)
    {
        var token = stop.Token;
        Task.Run(async () =>
        {
            var reader = new ScreenReader(Strip.Width, Strip.Height);
            var sinceGood = System.Diagnostics.Stopwatch.StartNew();
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(33)); // the addon updates ten times a second
            int lastCounter = -1;
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    (StripState?, StripError, int) result;
                    // Nothing read here may stop the reading: a screen locked or on a secure desktop fails the copy,
                    // and anything else goes in the error log.
                    try { result = Strip.Decode(reader.Read(x, y)); }
                    catch (InvalidOperationException) { result = (null, StripError.NoSync, 0); }
                    catch (Exception e)
                    {
                        Settings.LogError(e);
                        result = (null, StripError.NoSync, 0);
                    }
                    if (result.Item2 == StripError.None)
                    {
                        sinceGood.Restart();
                        if (result.Item1!.Counter == lastCounter) continue; // read already
                        lastCounter = result.Item1.Counter;
                    }
                    else if (sinceGood.Elapsed > Fresh)
                    {
                        reader.Dispose();
                        reader = new ScreenReader(Strip.Width, Strip.Height);
                        sinceGood.Restart();
                    }
                    Updated?.Invoke(result);
                }
            }
            catch (OperationCanceledException) { } // closing
            finally { reader.Dispose(); }
        }, token);
    }

    public void Dispose() => stop.Cancel();
}
