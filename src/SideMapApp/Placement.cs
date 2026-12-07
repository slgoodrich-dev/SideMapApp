using System.Runtime.InteropServices;

namespace SideMapApp;

/// <summary>Where the window sits when not maximized, in physical pixels, and whether it's maximized.</summary>
public sealed record WindowSpot(int Left, int Top, int Right, int Bottom, bool Maximized);

/// <summary>Saves and restores the window's place the way Windows does it (GetWindowPlacement), so a maximized
/// window remembers the size it goes back to.</summary>
public static class Placement
{
    const int Header = 260; // physical pixels above the map at 150%: title bar plus the zone, coordinates and status lines
    const double MapShape = 1002.0 / 668; // width over height of a zone map

    /// <summary>The first-run window: as wide as most of the monitor, as tall as a zone map needs, near its top.</summary>
    public static WindowSpot FirstSpot(MonitorInfo m)
    {
        double w = m.Width * 0.9, h = Math.Min(w / MapShape + Header, m.Height * 0.9);
        w = Math.Min(w, (h - Header) * MapShape);
        int left = m.Left + (int)((m.Width - w) / 2), top = m.Top + Math.Min(m.Height / 10, (int)((m.Height - h) / 2));
        return new WindowSpot(left, top, left + (int)w, top + (int)h, false);
    }

    public static WindowSpot Read(IntPtr window)
    {
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        GetWindowPlacement(window, ref p);
        // Closed while minimized: remember whether it was maximized before that.
        bool maximized = p.showCmd == SW_SHOWMAXIMIZED || (p.showCmd == SW_SHOWMINIMIZED && (p.flags & WPF_RESTORETOMAXIMIZED) != 0);
        var r = p.rcNormalPosition;
        // A window snapped to part of a monitor counts as normal, and its "normal" place is where it was before
        // the snap. Where it is now is where to reopen.
        if (p.showCmd == SW_SHOWNORMAL && GetWindowRect(window, out var now)) r = now;
        return new WindowSpot(r.Left, r.Top, r.Right, r.Bottom, maximized);
    }

    public static void Apply(IntPtr window, WindowSpot spot)
    {
        var p = new WINDOWPLACEMENT
        {
            length = Marshal.SizeOf<WINDOWPLACEMENT>(),
            showCmd = spot.Maximized ? SW_SHOWMAXIMIZED : SW_SHOWNORMAL,
            rcNormalPosition = new RECT { Left = spot.Left, Top = spot.Top, Right = spot.Right, Bottom = spot.Bottom },
        };
        SetWindowPlacement(window, ref p);
    }

    /// <summary>A dark title bar to match the window (Windows 11; older Windows ignores it).</summary>
    public static void DarkTitleBar(IntPtr window)
    {
        int on = 1;
        DwmSetWindowAttribute(window, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
    }

    const int SW_SHOWNORMAL = 1, SW_SHOWMINIMIZED = 2, SW_SHOWMAXIMIZED = 3, WPF_RESTORETOMAXIMIZED = 2;
    const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public POINT ptMinPosition, ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
