using System.IO;
using SideMapApp;
using Xunit;

public class MonitorTests
{
    // Your desk: 4K main monitor, a portrait monitor each side.
    static readonly List<MonitorInfo> Desk =
    [
        new(@"\\.\DISPLAY2", 3840, -886, 2160, 3840, false),
        new(@"\\.\DISPLAY1", 0, 0, 3840, 2160, true),
        new(@"\\.\DISPLAY3", -2160, -853, 2160, 3840, false),
    ];

    [Fact]
    public void PicksTheRightPortraitMonitorFirstTime() =>
        Assert.Equal(@"\\.\DISPLAY2", Monitors.Choose(Desk, "").Device);

    [Fact]
    public void KeepsTheSavedMonitor() =>
        Assert.Equal(@"\\.\DISPLAY3", Monitors.Choose(Desk, @"\\.\DISPLAY3").Device);

    [Fact]
    public void ForgetsASavedMonitorThatIsGone() =>
        Assert.Equal(@"\\.\DISPLAY2", Monitors.Choose(Desk, @"\\.\DISPLAY9").Device);

    [Fact]
    public void FallsBackToThePrimaryAlone() =>
        Assert.Equal(@"\\.\DISPLAY1", Monitors.Choose([Desk[1]], "").Device);

    [Fact]
    public void ASavedWindowOnTheLeftMonitorStillShows() =>
        Assert.True(Monitors.Shows(Desk, new WindowSpot(-2000, -500, -200, 1000, false)));

    [Fact]
    public void AWindowLeftOnAnUnpluggedMonitorStartsFresh() =>
        Assert.False(Monitors.Shows([Desk[1]], new WindowSpot(-2000, -500, -200, 1000, false)));

    [Fact]
    public void AWindowWithOnlyASliverShowingStartsFresh() =>
        Assert.False(Monitors.Shows(Desk, new WindowSpot(5960, 0, 7000, 900, false))); // 40 px on the right monitor

    [Fact]
    public void FirstWindowFitsAZoneMapOnThePortraitMonitor()
    {
        var spot = Placement.FirstSpot(Desk[0]);
        Assert.Equal(1944, spot.Right - spot.Left); // 90% of 2160
        Assert.InRange(spot.Bottom - spot.Top, 1500, 1600); // the map's 1296 plus the header
        Assert.True(Monitors.Shows(Desk, spot));
        Assert.True(spot.Left >= Desk[0].Left && spot.Right <= Desk[0].Left + Desk[0].Width);
    }

    [Fact]
    public void FirstWindowOnALandscapeMonitorIsLimitedByHeight()
    {
        var spot = Placement.FirstSpot(Desk[1]);
        Assert.True(spot.Bottom - spot.Top <= 2160 * 0.9 + 1);
        Assert.True(spot.Top >= 0 && spot.Bottom <= 2160);
    }
}

public class PixelsTests
{
    static byte[] Solid(int w, int h, byte b, byte g, byte r, byte a)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++) { px[i * 4] = b; px[i * 4 + 1] = g; px[i * 4 + 2] = r; px[i * 4 + 3] = a; }
        return px;
    }

    [Fact]
    public void ATileHangingOffTheEdgeIsClipped()
    {
        var canvas = new byte[4 * 4 * 4];
        Pixels.Draw(canvas, 4, 4, Solid(4, 4, 1, 2, 3, 255), 4, 4, 2, 2, blend: false);
        Assert.Equal(0, canvas[(1 * 4 + 1) * 4 + 2]);    // above and left of the tile: untouched
        Assert.Equal(3, canvas[(3 * 4 + 3) * 4 + 2]);    // bottom right corner: tile red
    }

    [Fact]
    public void AnOverlayMixesByItsAlpha()
    {
        var canvas = Solid(1, 1, 0, 0, 0, 255);
        Pixels.Draw(canvas, 1, 1, Solid(1, 1, 200, 200, 200, 128), 1, 1, 0, 0, blend: true);
        Assert.Equal(100, canvas[0]); // half of 200 over black, rounded
        Assert.Equal(255, canvas[3]);
    }

    [Fact]
    public void ASoftEdgeOnNothingKeepsItsColor()
    {
        var canvas = new byte[4]; // nothing yet
        Pixels.Draw(canvas, 1, 1, Solid(1, 1, 200, 200, 200, 128), 1, 1, 0, 0, blend: true);
        Assert.Equal(200, canvas[0]); // not darkened by the nothing under it
        Assert.Equal(128, canvas[3]);
    }

    [Fact]
    public void ANegativeOffsetStartsInsideTheTile()
    {
        var canvas = new byte[2 * 1 * 4];
        var tile = new byte[3 * 1 * 4];
        tile[2] = 10; tile[6] = 20; tile[10] = 30; // reds 10, 20, 30
        Pixels.Draw(canvas, 2, 1, tile, 3, 1, -1, 0, blend: false);
        Assert.Equal(20, canvas[2]);
        Assert.Equal(30, canvas[6]);
    }
}

public class GameDataTests
{
    [Fact]
    public void FindsTheForeverBuildInBuildInfo()
    {
        var dir = Directory.CreateTempSubdirectory();
        File.WriteAllText(Path.Combine(dir.FullName, ".build.info"),
            "Branch!STRING:0|Active!DEC:1|Version!STRING:0|Product!STRING:0\n" +
            "us|1|12.1.5.70961|wow\nus|1|1.60.1.71037|wowf\n");
        Assert.Equal("1.60.1.71037", GameData.InstalledBuild(dir.FullName));
    }

    // A zone 4 by 4, bare red, with two pieces: green top right (at 2,0) and blue bottom left (at 0,2).
    static (string Folder, MapEntry Zone) Zone()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        void Save(string file, int w, int h, byte b, byte g, byte r)
        {
            var bgra = Enumerable.Range(0, w * h).SelectMany(_ => new byte[] { b, g, r, 255 }).ToArray();
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource
                .Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, bgra, w * 4)));
            using var stream = File.Create(Path.Combine(dir, file));
            encoder.Save(stream);
        }
        Save("bare.png", 4, 4, 0, 0, 255);
        Save("green.png", 2, 2, 0, 255, 0);
        Save("blue.png", 2, 2, 255, 0, 0);
        return (dir, new MapEntry(1, "Zone", 0, 3, "art.png", 4, 4, Bare: "bare.png",
            Overlays: [new Overlay(2, 0, "green.png"), new Overlay(0, 2, "blue.png")]));
    }

    static byte[] At((byte[] Bgra, int W, int H) p, int x, int y) => p.Bgra[((y * p.W + x) * 4)..((y * p.W + x) * 4 + 3)];

    [Fact]
    public void AZoneShowsOnlyThePiecesYouveExplored()
    {
        var (folder, zone) = Zone();
        var shown = GameData.Explored(folder, zone, new HashSet<(int X, int Y)> { (2, 0) });
        Assert.Equal(new byte[] { 0, 255, 0 }, At(shown, 3, 1)); // explored: green
        Assert.Equal(new byte[] { 0, 0, 255 }, At(shown, 1, 3)); // not explored: bare
        Assert.Equal(new byte[] { 0, 0, 255 }, At(shown, 0, 0));
    }

    [Fact]
    public void UnexploredLandShownIsShaded()
    {
        var (folder, zone) = Zone();
        var shown = GameData.Explored(folder, zone, new HashSet<(int X, int Y)> { (2, 0) },
            System.Windows.Media.Color.FromArgb(128, 0, 0, 0));
        Assert.Equal(new byte[] { 0, 255, 0 }, At(shown, 3, 1)); // explored: as it is
        Assert.Equal(new byte[] { 127, 0, 0 }, At(shown, 1, 3)); // unexplored: there, half way to the shade
        Assert.Equal(new byte[] { 0, 0, 255 }, At(shown, 0, 0)); // the bare art round it: as it is
    }

    [Fact]
    public void AZoneNotHeardOfIsBare()
    {
        var (folder, zone) = Zone();
        var shown = GameData.Explored(folder, zone, null);
        Assert.Equal(new byte[] { 0, 0, 255 }, At(shown, 3, 1));
        Assert.Equal(new byte[] { 0, 0, 255 }, At(shown, 1, 3));
    }

    [Fact]
    public void SaysSoWhenForeverIsNotInstalled()
    {
        var dir = Directory.CreateTempSubdirectory();
        File.WriteAllText(Path.Combine(dir.FullName, ".build.info"), "Version!STRING:0|Product!STRING:0\n12.1.5|wow\n");
        Assert.Throws<InvalidOperationException>(() => GameData.InstalledBuild(dir.FullName));
    }

    // Builds the real map pictures from the installed game. Slow and needs the game installed, so it only runs
    // when SIDEMAP_GAME_TEST is set:  set SIDEMAP_GAME_TEST=1 && dotnet test
    [Fact]
    public void BuildsMapsFromTheInstalledGame()
    {
        if (Environment.GetEnvironmentVariable("SIDEMAP_GAME_TEST") != "1") return;
        MapIndex? index = null;
        var thread = new Thread(() => index = GameData.Build(Settings.Load().GamePath, new Progress<string>()));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.NotNull(index);
        var elwynn = index.Maps.Single(m => m.Id == 1429);
        Assert.Equal("Elwynn Forest", elwynn.Name);
        Assert.Equal(1002, elwynn.Width);
        Assert.Contains(index.Maps, m => m.Name == "Zephras Isle");
        Assert.True(File.Exists(Path.Combine(GameData.FolderFor(index.Build), elwynn.Art)));

        var durotar = index.Maps.Single(m => m.Id == 1411);
        Assert.Equal(0.517, durotar.Rect!.Left, 3); // east of middle on Kalimdor
        Assert.True(File.Exists(Path.Combine(GameData.FolderFor(index.Build), durotar.Mask!)));
        Assert.True(File.Exists(Path.Combine(GameData.FolderFor(index.Build), durotar.Bare!))); // its art with no land explored
        Assert.NotEmpty(durotar.Overlays!);                                                    // and each piece by itself
        Assert.All(durotar.Overlays!, o => Assert.True(File.Exists(Path.Combine(GameData.FolderFor(index.Build), o.File))));
        Assert.Null(index.Maps.Single(m => m.Id == 1454).Bare);          // a city shows whole
        Assert.NotNull(index.Maps.Single(m => m.Id == 1454).Rect);       // Orgrimmar is placed...
        Assert.Null(index.Maps.Single(m => m.Id == 1454).Mask);          // ...but has no land outline of its own
        Assert.Null(index.Maps.Single(m => m.Id == 2521).Rect);          // Zephras Isle isn't placed on Azeroth
        Assert.NotNull(index.Maps.Single(m => m.Id == 1414).Rect);       // Kalimdor is
    }
}

public class LruTests
{
    [Fact]
    public void KeepsTheMostRecentlyUsed()
    {
        var cache = new Lru<int, string>(2);
        cache[1] = "a";
        cache[2] = "b";
        Assert.True(cache.TryGetValue(1, out _)); // 1 used again: 2 is now the oldest
        cache[3] = "c";
        Assert.False(cache.TryGetValue(2, out _));
        Assert.True(cache.TryGetValue(1, out var one));
        Assert.Equal("a", one);
        Assert.True(cache.TryGetValue(3, out _));
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void SettingAKeyAgainReplacesIt()
    {
        var cache = new Lru<int, string>(2);
        cache[1] = "a";
        cache[1] = "b";
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGetValue(1, out var value));
        Assert.Equal("b", value);
    }
}

public class PatternTests
{
    static void OnSta(Action test)
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception e) { failed = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed != null) throw failed;
    }

    static System.Windows.Rect TileOf(double left, double top, double x0, double y0, double s, double? holderLeft = null, double? holderTop = null)
    {
        var picture = System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8);
        var rect = OpenMapGround.Pattern(picture, new System.Windows.Rect(left, top, 64, 64));
        OpenMapGround.Tile(rect, x0, y0, s, s, holderLeft, holderTop);
        return ((System.Windows.Media.ImageBrush)rect.Fill).Viewport;
    }

    // WPF draws a tiled picture whose first tile lies many tiles off the shape in software: a 30 fps map.
    [Fact]
    public void ARepeatStartsWithinATileOfItsRectangle() => OnSta(() =>
    {
        var at = TileOf(400, 64, -9, -15, 21.6);
        Assert.InRange(at.X, 0, 21.6);
        Assert.InRange(at.Y, 0, 21.6);
        Assert.Equal(21.6, at.Width, 9);
        // the same repeats: a whole number of tiles from where they were asked to start, on the world
        Assert.Equal(19, (at.X + 400 + 9) / 21.6, 9);
        Assert.Equal(4, (at.Y + 64 + 15) / 21.6, 9);
    });

    [Fact]
    public void InAHolderTheRepeatsStillLieOnTheWorld() => OnSta(() =>
    {
        var at = TileOf(16, 16, -9, -15, 21.6, holderLeft: 1000, holderTop: 500);
        Assert.InRange(at.X, 0, 21.6);
        Assert.Equal(47, (at.X + 1000 + 9) / 21.6, 9);
        Assert.Equal(24, (at.Y + 500 + 15) / 21.6, 9);
    });
}
