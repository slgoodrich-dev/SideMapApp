using System.Runtime.InteropServices;

namespace SideMapApp;

/// <summary>A monitor's place on the desktop in physical pixels.</summary>
public sealed record MonitorInfo(string Device, int Left, int Top, int Width, int Height, bool Primary)
{
    public bool Portrait => Height > Width;
}

public static class Monitors
{
    /// <summary>Every monitor, in physical pixels (the app is per-monitor DPI aware).</summary>
    public static List<MonitorInfo> All()
    {
        var list = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (handle, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(handle, ref info))
            {
                var r = info.rcMonitor;
                list.Add(new MonitorInfo(info.szDevice, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top,
                    (info.dwFlags & 1) != 0));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>
    /// The monitor the window first opens on: the one named in settings if it's there, else the rightmost portrait
    /// side monitor, else the rightmost side monitor, else the primary.
    /// </summary>
    public static MonitorInfo Choose(IReadOnlyList<MonitorInfo> monitors, string saved)
    {
        var match = monitors.FirstOrDefault(m => m.Device == saved);
        if (match != null) return match;
        var sides = monitors.Where(m => !m.Primary).OrderByDescending(m => m.Left).ToList();
        return sides.FirstOrDefault(m => m.Portrait) ?? sides.FirstOrDefault() ?? monitors.First(m => m.Primary);
    }

    /// <summary>
    /// Whether enough of a saved window shows on some monitor to grab its title bar. A monitor that was
    /// unplugged since leaves the window nowhere, and it starts fresh instead.
    /// </summary>
    public static bool Shows(IReadOnlyList<MonitorInfo> monitors, WindowSpot spot) =>
        monitors.Any(m =>
            Math.Min(spot.Right, m.Left + m.Width) - Math.Max(spot.Left, m.Left) >= 100 &&
            Math.Min(spot.Bottom, m.Top + m.Height) - Math.Max(spot.Top, m.Top) >= 50);

    /// <summary>The monitor most of a window is on, by its name (\\.\DISPLAY2).</summary>
    public static string Of(IntPtr window)
    {
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        return GetMonitorInfo(MonitorFromWindow(window, 2), ref info) ? info.szDevice : ""; // 2: the nearest
    }

    delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [DllImport("user32.dll")]
    static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
}
