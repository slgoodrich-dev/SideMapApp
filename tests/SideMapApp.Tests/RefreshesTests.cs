using System.Diagnostics;
using System.Runtime.InteropServices;
using SideMapApp;
using Xunit;

// Runs against this machine's own monitors.
public class RefreshesTests
{
    [Fact]
    public void CountsEachMonitorsRefreshesAtItsRate()
    {
        var clock = Stopwatch.StartNew();
        foreach (var monitor in Monitors.All())
        {
            var mode = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            Assert.True(EnumDisplaySettings(monitor.Device, -1, ref mode)); // -1: its current mode
            long told = 0;
            bool failed = false;
            using var refreshes = Refreshes.Open(monitor.Device, clock, _ => Interlocked.Increment(ref told), _ => failed = true);
            Assert.NotNull(refreshes);
            Thread.Sleep(100);
            var (count, start) = (Interlocked.Read(ref told), clock.Elapsed);
            Thread.Sleep(1000);
            double rate = (Interlocked.Read(ref told) - count) / (clock.Elapsed - start).TotalSeconds;
            Assert.InRange(rate, mode.dmDisplayFrequency * 0.95, mode.dmDisplayFrequency * 1.05);
            Assert.InRange(clock.Elapsed - refreshes.At, TimeSpan.Zero, TimeSpan.FromSeconds(2.0 / mode.dmDisplayFrequency));
            Assert.False(failed);
        }
    }

    [Fact]
    public void AfterStoppingItTellsNoMore()
    {
        long told = 0;
        var refreshes = Refreshes.Open(Monitors.All()[0].Device, Stopwatch.StartNew(), _ => Interlocked.Increment(ref told), _ => { });
        Assert.NotNull(refreshes);
        Thread.Sleep(100);
        refreshes.Dispose();
        Thread.Sleep(50); // (one already being told)
        var count = Interlocked.Read(ref told);
        Thread.Sleep(200);
        Assert.Equal(count, Interlocked.Read(ref told));
    }

    [Fact]
    public void AMonitorThatIsntThereGivesNone()
    {
        Assert.Null(Refreshes.Open(@"\\.\DISPLAY99", Stopwatch.StartNew(), _ => { }, _ => { }));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE devMode);
}
