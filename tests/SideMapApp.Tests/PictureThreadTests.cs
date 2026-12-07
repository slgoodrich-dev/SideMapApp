using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SideMapApp;
using Xunit;

[CollectionDefinition("Window classes", DisableParallelization = true)]
public class WindowClassesCollection { }

// WPF gives each thread that makes a picture a dispatcher, and with it a window, whose class is registered in the
// session's table of names (16,384 for every app together) and stays as long as the app runs unless the dispatcher
// shuts down. The app made a thread for every batch of game pictures: each one leaked a class, and each needed a new
// window, so when Windows refused windows for a few minutes, the next batch crashed the app. (These run alone: other
// tests make pictures, and their classes would be counted.)
[Collection("Window classes")]
public class PictureThreadTests
{
    [Fact]
    public void GamePicturesLoadEveryBatchOnTheSameThread()
    {
        var cache = Directory.CreateTempSubdirectory().FullName;
        var png = Convert.FromBase64String( // one pixel
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        string[] names = Enumerable.Range(1, 20).Select(i => $"f:{i}").ToArray();
        foreach (var name in names) // kept from an earlier read, so they load without the game
            File.WriteAllBytes(Path.Combine(cache, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(name))) + ".png"), png);
        var pictures = new GamePictures("no game here", cache, "no atlases");
        void Load(string name) // on its own: a batch of one
        {
            var came = new ManualResetEventSlim();
            pictures.Loaded += came.Set;
            Assert.Null(pictures.Get(name));
            Assert.True(came.Wait(TimeSpan.FromSeconds(10)));
            pictures.Loaded -= came.Set;
            Assert.NotNull(pictures.Get(name));
            Thread.Sleep(50); // (the batch over)
        }
        int start = WindowClasses();
        Load(names[0]);
        int before = WindowClasses();
        Assert.Equal(start + 1, before); // the loading thread's window
        foreach (var name in names[1..]) Load(name);
        Assert.Equal(before, WindowClasses()); // no new window for any batch after
    }

    [Fact]
    public async Task PicturesMadeOnTheirOwnThreadComeBackAndLeaveNoWindowClassesBehind()
    {
        int before = WindowClasses();
        for (int i = 0; i < 10; i++)
        {
            var picture = await PictureThread.Run(() =>
            {
                var made = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
                made.Freeze();
                return made;
            });
            Assert.Equal(1, picture.PixelWidth); // usable here, its thread gone
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => PictureThread.Run<int>(() => throw new InvalidDataException()));
        Assert.True(SpinWait.SpinUntil(() => WindowClasses() <= before, TimeSpan.FromSeconds(5)),
            $"{WindowClasses() - before} window classes left behind");
    }

    // WPF's window classes in the session's table ("HwndWrapper[<app>;<thread>;<guid>]") that this process registered:
    // another run's test host has the same name, and may still be going away.
    static int WindowClasses()
    {
        var self = GetModuleHandle(null);
        var name = new StringBuilder(512);
        int count = 0;
        for (uint atom = 0xC000; atom <= 0xFFFF; atom++)
        {
            name.Clear();
            var info = new WNDCLASSEX { cbSize = Marshal.SizeOf<WNDCLASSEX>() };
            if (GetClipboardFormatName(atom, name, name.Capacity) > 0 && name.ToString().StartsWith("HwndWrapper[")
                && GetClassInfoEx(self, name.ToString(), ref info))
                count++;
        }
        return count;
    }

    // Reads any name in the session's table, a window class's too.
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClipboardFormatName(uint format, StringBuilder name, int max);

    [StructLayout(LayoutKind.Sequential)]
    struct WNDCLASSEX
    {
        public int cbSize, style;
        public IntPtr wndProc;
        public int clsExtra, wndExtra;
        public IntPtr instance, icon, cursor, background, menuName, className, iconSmall;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetClassInfoEx(IntPtr instance, string name, ref WNDCLASSEX info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string? name);
}
