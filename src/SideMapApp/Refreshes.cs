using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SideMapApp;

/// <summary>
/// A monitor's refreshes as they happen, on a thread of its own that waits for each. WPF raises its frames at the main
/// monitor's rate (240 a second here) whatever monitor the window is on, and a 60 Hz one shows only one of every four:
/// the window draws once a refresh of its own monitor instead.
/// </summary>
public sealed class Refreshes : IDisposable
{
    readonly Stopwatch clock;
    readonly Action<Refreshes> refreshed, failed;
    long at; // the clock's ticks at the last refresh
    volatile bool stop;

    public string Device { get; }

    /// <summary>When the last refresh was, on the clock given.</summary>
    public TimeSpan At => TimeSpan.FromTicks(Interlocked.Read(ref at));

    Refreshes(string device, Stopwatch clock, Action<Refreshes> refreshed, Action<Refreshes> failed, uint adapter, uint source)
    {
        (Device, this.clock, this.refreshed, this.failed) = (device, clock, refreshed, failed);
        new Thread(() => Wait(adapter, source)) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Refreshes" }.Start();
    }

    /// <summary>
    /// Starts on a monitor, by its name (\\.\DISPLAY2): tells each refresh, and if waiting fails (the monitor went),
    /// on its own thread. Null where Windows can't wait for them.
    /// </summary>
    public static Refreshes? Open(string device, Stopwatch clock, Action<Refreshes> refreshed, Action<Refreshes> failed)
    {
        var open = new OpenAdapter { DeviceName = device };
        return D3DKMTOpenAdapterFromGdiDisplayName(ref open) == 0
            ? new Refreshes(device, clock, refreshed, failed, open.Adapter, open.Source)
            : null;
    }

    void Wait(uint adapter, uint source)
    {
        var wait = new WaitForRefresh { Adapter = adapter, Source = source };
        while (!stop)
        {
            if (D3DKMTWaitForVerticalBlankEvent(ref wait) != 0)
            {
                if (!stop) failed(this);
                break;
            }
            Interlocked.Exchange(ref at, clock.Elapsed.Ticks);
            if (!stop) refreshed(this);
        }
        var close = new CloseAdapter { Adapter = adapter };
        D3DKMTCloseAdapter(ref close);
    }

    /// <summary>Stops at the next refresh, telling no more.</summary>
    public void Dispose() => stop = true;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct OpenAdapter
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public uint Adapter;
        public uint LuidLow;
        public int LuidHigh;
        public uint Source;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WaitForRefresh { public uint Adapter, Device, Source; }

    [StructLayout(LayoutKind.Sequential)]
    struct CloseAdapter { public uint Adapter; }

    [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromGdiDisplayName(ref OpenAdapter open);
    [DllImport("gdi32.dll")] static extern int D3DKMTWaitForVerticalBlankEvent(ref WaitForRefresh wait);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CloseAdapter close);
}
