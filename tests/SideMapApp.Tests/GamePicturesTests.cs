using System.IO;
using System.Security.Cryptography;
using System.Text;
using SideMapApp;
using Xunit;

// (With the window class tests: these make pictures on GamePictures' thread.)
[Collection("Window classes")]
public class GamePicturesTests
{
    // The map asks again for a picture it hasn't got yet each time the view moves, so often while it's being read. It
    // was read twice and counted twice against the budget, but let go once: past 64 MB of that, every picture was
    // dropped as it came, and the minimap close up never showed.
    [Fact]
    public void APictureAskedForAgainWhileItLoadsDoesntUseUpTheBudget()
    {
        var cache = Directory.CreateTempSubdirectory().FullName;
        void Keep(string name, int side) => GameData.SavePng(
            Path.Combine(cache, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(name))) + ".png"),
            new byte[side * side * 4], side, side);
        Keep("f:1", 2048); // 16 MB of pixels: long enough to read for the map to ask again meanwhile
        Keep("f:2", 1);
        Keep("f:3", 1);
        var pictures = new GamePictures("no game here", cache, "no atlases");
        Assert.NotNull(Wait("f:3")); // (the loading thread started)
        for (int i = 0; i < 8; i++)
        {
            Assert.NotNull(Wait("f:1", 0)); // asked again and again as it's read, as the map does
            Thread.Sleep(500); // (all read)
            Assert.NotNull(pictures.Get("f:1"));
            pictures.Forget("f:1");
        }
        Assert.NotNull(Wait("f:2"));

        (byte[], int, int)? Wait(string name, int every = 20)
        {
            for (var waited = System.Diagnostics.Stopwatch.StartNew(); waited.ElapsedMilliseconds < 3000;)
            {
                if (pictures.Get(name) is { } picture) return picture;
                Thread.Sleep(every);
            }
            return null;
        }
    }
}
