using System.IO;
using System.Windows.Media;
using SideMapApp;
using Xunit;

public class TgaTests
{
    // A TGA header: true color (2) or run-length packed (10), 32 bits a pixel, rows bottom up unless topDown.
    static List<byte> Header(int type, int w, int h, bool topDown = false) =>
        [0, 0, (byte)type, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)w, 0, (byte)h, 0, 32, (byte)(topDown ? 0x28 : 0x08)];

    [Fact]
    public void ReadsAPlainPictureTheRightWayUp()
    {
        var file = Header(2, 1, 2);
        file.AddRange([1, 2, 3, 255]);   // bottom row first
        file.AddRange([9, 8, 7, 128]);   // then the top
        var (bgra, w, h) = Tga.Read(file.ToArray());
        Assert.Equal((1, 2), (w, h));
        Assert.Equal(new byte[] { 9, 8, 7, 128, 1, 2, 3, 255 }, bgra);
    }

    [Fact]
    public void ReadsRunsAndLiteralsWhenPacked()
    {
        var file = Header(10, 3, 1, topDown: true);
        file.AddRange([0x81, 5, 5, 5, 255]);        // a run: the next pixel twice
        file.AddRange([0x00, 1, 2, 3, 4]);          // a literal: one pixel as it is
        var (bgra, _, _) = Tga.Read(file.ToArray());
        Assert.Equal(new byte[] { 5, 5, 5, 255, 5, 5, 5, 255, 1, 2, 3, 4 }, bgra);
    }

    [Fact]
    public void SaysSoForAKindItCannotRead() =>
        Assert.Throws<InvalidDataException>(() => Tga.Read(Header(1, 1, 1).Concat(new byte[4]).ToArray()));
}

public class IconChoiceTests
{
    static readonly string Icons = @"D:\World of Warcraft\_forever_\Interface\AddOns\Questie\Icons";

    [Fact]
    public void AChoiceReplacesTheDefault()
    {
        var art = new QuestieArt(Icons);
        Assert.Equal("slay", art.FileOf(1));
        Assert.True(art.Choose(new Dictionary<int, string> { [1] = "node" }));
        Assert.Equal("node", art.FileOf(1));
        Assert.Equal("loot", art.FileOf(2)); // types not chosen keep the default
    }

    [Fact]
    public void APathIsNeverTakenForAPicture()
    {
        var art = new QuestieArt(Icons);
        art.Choose(new Dictionary<int, string>
        {
            [1] = @"..\..\..\Windows\win", [2] = @"\\server\share\x", [3] = @"C:\x", [4] = "node",
        });
        Assert.Equal("slay", art.FileOf(1)); // refused: the default stays
        Assert.Equal("loot", art.FileOf(2));
        Assert.Equal("event", art.FileOf(3));
        Assert.Equal("node", art.FileOf(4));
        Assert.True(QuestieArt.BareName("node_cut"));
        Assert.False(QuestieArt.BareName("node.tga"));
    }

    [Fact]
    public void TheSameChoicesAgainAreNotNews()
    {
        var art = new QuestieArt(Icons);
        art.Choose(new Dictionary<int, string> { [1] = "node" });
        Assert.False(art.Choose(new Dictionary<int, string> { [1] = "node" }));
    }

    // Draws Questie's real pictures when Questie is installed here.
    [Fact]
    public void DrawsTheNodeDotFromItsTga()
    {
        if (!Directory.Exists(Icons)) return;
        var art = new QuestieArt(Icons);
        art.Choose(new Dictionary<int, string> { [1] = "node", [2] = "no_such_picture" });
        var dot = art.Icon(1, Colors.White)!;
        var pixels = new byte[dot.PixelWidth * dot.PixelHeight * 4];
        dot.CopyPixels(pixels, dot.PixelWidth * 4, 0);
        int middle = (dot.PixelHeight / 2 * dot.PixelWidth + dot.PixelWidth / 2) * 4;
        Assert.True(pixels[middle + 3] > 200);   // the dot's middle is solid
        Assert.True(pixels[3] < 50);             // its corner is clear
        Assert.NotNull(art.Icon(2, Colors.White)); // a picture that isn't there falls back to the default
    }
}

public class TownsfolkTests
{
    static readonly string Icons = @"D:\World of Warcraft\_forever_\Interface\AddOns\Questie\Icons";

    [Fact]
    public void OnlyPicturesTheAppReadsAreKept()
    {
        var asked = new List<string>();
        var art = new QuestieArt(Icons, reference => { asked.Add(reference); return null; });
        art.Townsfolk(["q:..\\..\\x", "g:C:\\x", "x:what", "g:\\\\server\\share", "f:133634", "g:Interface\\Minimap\\tracking\\flightmaster"]);
        Assert.Null(art.Icon(Pin.Townsfolk, Colors.White));     // a path dressed as a Questie picture: refused
        Assert.Null(art.Icon(Pin.Townsfolk + 1, Colors.White)); // a drive: refused
        Assert.Null(art.Icon(Pin.Townsfolk + 2, Colors.White)); // a kind it doesn't know
        art.Icon(Pin.Townsfolk + 3, Colors.White);
        art.Icon(Pin.Townsfolk + 4, Colors.White);
        art.Icon(Pin.Townsfolk + 5, Colors.White);
        // Only the game references reach the game's files, where a path is just looked up by its hash.
        Assert.Equal(["g:\\\\server\\share", "f:133634", "g:Interface\\Minimap\\tracking\\flightmaster"], asked);
    }

    [Fact]
    public void ANetworkPathOnlyEverGoesToTheGameFilesByHash() =>
        // Backslashes are path characters, so this reaches GamePictures, which only hashes it to look it up in the
        // game's files: it never opens anything on disk or on the network.
        Assert.True(GamePictures.Readable("g:\\\\server\\share"));

    [Fact]
    public void QuestiesOwnTownsfolkPicturesLoad()
    {
        if (!Directory.Exists(Icons)) return;
        var art = new QuestieArt(Icons);
        Assert.True(art.Townsfolk(["q:mstone"]));
        Assert.NotNull(art.Icon(Pin.Townsfolk, Colors.White));
        Assert.False(art.Townsfolk(["q:mstone"])); // the same again is no news
    }

    [Fact]
    public void APictureOnItsWayKeepsTheOneBefore()
    {
        // After a reload the list comes again from nothing; numbers don't change, so the pictures had stay till then
        var art = new QuestieArt(Icons);
        art.Townsfolk(["f:133634", "g:Interface\\Minimap\\tracking\\repair"]);
        Assert.False(art.Townsfolk([null, null]));
        Assert.Equal("g:Interface\\Minimap\\tracking\\repair", art.PictureOf(new Pin(0.5, 0.5, Pin.Townsfolk + 1, 0, 255, 255, 255, 0)));
        Assert.True(art.Townsfolk([null, "f:136065"]));
        Assert.Equal("f:136065", art.PictureOf(new Pin(0.5, 0.5, Pin.Townsfolk + 1, 0, 255, 255, 255, 0)));
        Assert.Equal("f:133634", art.PictureOf(new Pin(0.5, 0.5, Pin.Townsfolk, 0, 255, 255, 255, 0)));
    }

    [Fact]
    public void OnlyTheGamesAtlasesBesidesTheMapPinAreFlightPoints()
    {
        var art = new QuestieArt(Icons, _ => null);
        art.Townsfolk(["a:taxinode_horde", "a:waypoint-mappin-untracked", "g:flightmaster", "q:mstone"]);
        Assert.True(art.FlightPoint(Picture(0)));
        Assert.False(art.FlightPoint(Picture(1))); // your map pin
        Assert.False(art.FlightPoint(Picture(2))); // Questie's flight master townsfolk pin
        Assert.False(art.FlightPoint(Picture(3)));
    }

    [Fact]
    public void YourMapPinIsTwiceATownsfolkPinAsAFlightPointIs()
    {
        var art = new QuestieArt(Icons, _ => null);
        art.Townsfolk(["a:taxinode_horde", "a:waypoint-mappin-untracked", "q:mstone"]);
        double townsfolk = QuestieArt.Size(Pin.Townsfolk);
        Assert.Equal(2 * townsfolk, art.SizeOf(Picture(0)));
        Assert.Equal(2 * townsfolk, art.SizeOf(Picture(1))); // your map pin
        Assert.Equal(townsfolk, art.SizeOf(Picture(2)));
    }

    // A pin with picture n: 30 a icon (32-61), the overlay bits counting thirties.
    internal static Pin Picture(int n) => new(0.5, 0.5, Pin.Townsfolk + n % 30, n / 30, 255, 255, 255, 0);

    [Fact]
    public void PastThirtyTheOverlayBitsCountThirties()
    {
        var art = new QuestieArt(Icons, _ => null);
        art.Townsfolk(Enumerable.Range(0, 40).Select(i => (string?)$"f:{1000 + i}").ToList());
        Assert.Equal("f:1035", art.PictureOf(Picture(35)));
        Assert.Equal("f:1005", art.PictureOf(Picture(5)));
    }

    [Fact]
    public void TownsfolkSitUnderQuestPinsAtGiverSize() =>
        Assert.Equal(QuestieArt.Size(6), QuestieArt.Size(Pin.Townsfolk + 3));

    // Reads real game pictures from the installed game. Slow, so it only runs when SIDEMAP_GAME_TEST is set.
    [Fact]
    public void ReadsGamePicturesByPathAndById()
    {
        if (Environment.GetEnvironmentVariable("SIDEMAP_GAME_TEST") != "1") return;
        var cache = Directory.CreateTempSubdirectory().FullName;
        var settings = Settings.Load();
        var atlases = Path.Combine(GameData.FolderFor(GameData.InstalledBuild(settings.GamePath)), "atlases.txt");
        string[] names = ["g:Interface\\Minimap\\tracking\\flightmaster", "f:133634", "a:Dungeon"];
        (byte[] Bgra, int W, int H)? Read(GamePictures from)
        {
            var came = new ManualResetEventSlim();
            from.Loaded += () => { if (names.All(n => from.Get(n) != null)) came.Set(); };
            foreach (var name in names) Assert.Null(from.Get(name)); // loading, even from the cache
            Assert.True(came.Wait(TimeSpan.FromSeconds(60)));
            return from.Get("a:Dungeon");
        }
        var dungeon = Read(new GamePictures(settings.GamePath, cache, atlases))!.Value; // cut out of a bigger sheet: its own 50 x 50
        Assert.Equal((50, 50), (dungeon.W, dungeon.H));
        // Kept for next time (written just after they're said to be in), and read back without the game
        Assert.True(SpinWait.SpinUntil(() => Directory.GetFiles(cache, "*.png").Length == 3, TimeSpan.FromSeconds(10)));
        Assert.Equal((50, 50), Read(new GamePictures("no game here", cache, atlases)) is { } kept ? (kept.W, kept.H) : default);
    }
}

public class OutlineTests
{
    [Fact]
    public void APictureGetsADarkEdgeAroundIt()
    {
        var (bgra, w, h) = QuestieArt.Outline([255, 255, 255, 255], 1, 1); // one white pixel
        Assert.Equal((5, 5), (w, h));                    // two pixels of edge all round
        Assert.Equal(255, bgra[(2 * 5 + 2) * 4]);        // the pixel itself, still white
        Assert.Equal(0, bgra[(2 * 5 + 1) * 4]);          // its edge: black ...
        Assert.True(bgra[(2 * 5 + 1) * 4 + 3] > 200);    // ... and mostly solid
    }
}

public class PinBoardTipsTests
{
    [Fact]
    public void ListsEveryTipOfTheSetOnShow()
    {
        var board = new PinBoard();
        Slot Tip(int index, string text)
        {
            var chunk = new byte[40];
            System.Text.Encoding.UTF8.GetBytes(text).CopyTo(chunk, 0);
            return new Slot(new PinPacket(65535, 1, 0, 0, []), new TipPacket(1, index, 2, 0, true, 0, chunk));
        }
        board.Add(Tip(0, "1 node"));
        Assert.Equal(["1 node", null], board.Tips(65535));
        board.Add(Tip(1, "2 node"));
        Assert.Equal(["1 node", "2 node"], board.Tips(65535));
    }
}

public class BlizzardArtTests
{
    const string NoQuestie = @"C:\no\such\folder\Questie\Icons";

    // A picture of one color, as the game's files would give it.
    static (byte[] Bgra, int W, int H) Solid(int w, int h, byte b, byte g, byte r) =>
        (Enumerable.Range(0, w * h).SelectMany(_ => new byte[] { b, g, r, 255 }).ToArray(), w, h);

    static byte[] PixelsOf(System.Windows.Media.Imaging.BitmapSource image)
    {
        var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        return pixels;
    }

    // One pixel's BGRA in a picture w across.
    static byte[] At(byte[] pixels, int w, int x, int y) => pixels[((y * w + x) * 4)..((y * w + x) * 4 + 4)];

    [Fact]
    public void BlizzardsMarkerIsItsButtonWithTheIconOver()
    {
        var game = new Dictionary<string, (byte[], int, int)>
        {
            ["a:ui-questpoi-questnumber"] = Solid(4, 4, 10, 10, 10),
            ["a:quest-in-progress-icon-yellow"] = Solid(2, 2, 0, 200, 255),
            ["a:ui-questicon-turnin-normal"] = Solid(2, 2, 0, 0, 255),
        };
        var art = new QuestieArt(NoQuestie, reference => game.TryGetValue(reference, out var p) ? p : null);
        var marker = PixelsOf(art.Icon(Pin.BlizzardMarker, Colors.White)!);
        Assert.Equal(new byte[] { 10, 10, 10, 255 }, At(marker, 4, 0, 0)); // the button's edge
        Assert.Equal(new byte[] { 0, 200, 255, 255 }, At(marker, 4, 1, 1)); // the "..." in the middle
        Assert.Equal(new byte[] { 0, 200, 255, 255 }, At(marker, 4, 2, 2));
        var done = PixelsOf(art.Icon(Pin.BlizzardMarkerDone, Colors.White)!);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, At(done, 4, 2, 2)); // the "?"
    }

    [Fact]
    public void AMarkerStillLoadingIsAskedForAgain()
    {
        bool ready = false;
        var art = new QuestieArt(NoQuestie, reference => ready ? Solid(2, 2, 1, 2, 3) : null);
        Assert.Null(art.Icon(Pin.BlizzardMarker, Colors.White));
        ready = true;
        Assert.NotNull(art.Icon(Pin.BlizzardMarker, Colors.White));
    }

    [Fact]
    public void WithoutQuestieTheCorpseIsTheGamesOwn()
    {
        // The game's POI icons: 256 x 512, the corpse's cell 145-162 across and 1-18 down.
        var sheet = Solid(256, 512, 0, 0, 0);
        for (int y = 1; y < 18; y++)
            for (int x = 145; x < 162; x++) sheet.Bgra[(y * 256 + x) * 4 + 1] = 255;
        var art = new QuestieArt(NoQuestie, reference => reference == @"g:Interface\Minimap\POIIcons" ? sheet : null);
        var corpse = art.Icon(Pin.Corpse, Colors.White)!;
        Assert.Equal((17, 17), (corpse.PixelWidth, corpse.PixelHeight));
        Assert.All(PixelsOf(corpse).Chunk(4), p => Assert.Equal(255, p[1])); // all of it the cell, none of its neighbours
    }
}

public class StarterTests
{
    // A Questie Icons folder: the loot bag red, the cogwheel blue, both 100 square; the available "!" green, 10 square.
    static QuestieArt Questie()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        void Save(string name, int size, byte b, byte g, byte r)
        {
            var bgra = Enumerable.Range(0, size * size).SelectMany(_ => new byte[] { b, g, r, 255 }).ToArray();
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource
                .Create(size, size, 96, 96, PixelFormats.Bgra32, null, bgra, size * 4)));
            using var stream = File.Create(Path.Combine(dir, name + ".png"));
            encoder.Save(stream);
        }
        Save("loot", 100, 0, 0, 255);
        Save("object", 100, 255, 0, 0);
        Save("available", 10, 0, 255, 0);
        return new QuestieArt(dir);
    }

    static byte[] At(System.Windows.Media.Imaging.BitmapSource image, int x, int y)
    {
        var pixels = new byte[4];
        image.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixels, 4, 0);
        return pixels[..3];
    }

    [Fact]
    public void AQuestFromAnItemIsTheLootBagWithItsIconAsABadge()
    {
        var picture = Questie().Starter(1, 6, Colors.White)!;
        Assert.Equal(new byte[] { 0, 255, 0 }, At(picture, 80, 20)); // the badge: 0.62 of the bag, 0.07 in from the corner
        Assert.Equal(new byte[] { 0, 0, 255 }, At(picture, 96, 3));  // the corner it leaves
        Assert.Equal(new byte[] { 0, 0, 255 }, At(picture, 10, 90)); // the bag
    }

    [Fact]
    public void AQuestFromAnObjectIsTheCogwheelWithTheBadgeInItsCorner()
    {
        var picture = Questie().Starter(2, 6, Colors.White)!;
        Assert.Equal(new byte[] { 0, 255, 0 }, At(picture, 99, 0));
        Assert.Equal(new byte[] { 255, 0, 0 }, At(picture, 10, 90));
    }

    [Fact]
    public void OnlyTheBagTakesThePinsColor()
    {
        var picture = Questie().Starter(1, 6, Color.FromRgb(128, 128, 128))!;
        Assert.Equal(new byte[] { 0, 0, 128 }, At(picture, 10, 90));
        Assert.Equal(new byte[] { 0, 255, 0 }, At(picture, 80, 20));
    }
}

public class HandyNotesArtTests
{
    // Game pictures by reference, as GamePictures hands them over; Questie's folder somewhere else.
    static QuestieArt Art(Dictionary<string, (byte[] Bgra, int W, int H)> game, string icons = @"C:\no\such\folder\Questie\Icons") =>
        new(icons, reference => game.TryGetValue(reference, out var p) ? p : null);

    static (byte[] Bgra, int W, int H) Solid(int w, int h, byte b, byte g, byte r) =>
        (Enumerable.Range(0, w * h).SelectMany(_ => new byte[] { b, g, r, 255 }).ToArray(), w, h);

    static byte[] At(System.Windows.Media.Imaging.BitmapSource image, int x, int y)
    {
        var pixels = new byte[4];
        image.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixels, 4, 0);
        return pixels;
    }

    static System.Windows.Media.Imaging.BitmapSource Draw(QuestieArt art, string reference)
    {
        Assert.True(art.Townsfolk([reference]));
        return art.Icon(TownsfolkTests.Picture(0), Colors.White)!;
    }

    [Fact]
    public void APlainPictureIsItsFileWhole()
    {
        var picture = Draw(Art(new() { ["f:136065"] = Solid(8, 8, 0, 0, 255) }),
            "h:1.00;136065,0.0000,1.0000,0.0000,1.0000,ffffffff,1.00,n");
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, At(picture, picture.PixelWidth / 2, picture.PixelHeight / 2));
    }

    [Fact]
    public void ALayerIsItsCropInItsColor()
    {
        var sheet = Solid(8, 4, 0, 0, 255); // red, but the right half green
        for (int y = 0; y < 4; y++)
            for (int x = 4; x < 8; x++) (sheet.Bgra[(y * 8 + x) * 4 + 1], sheet.Bgra[(y * 8 + x) * 4 + 2]) = (255, 0);
        var picture = Draw(Art(new() { ["f:7"] = sheet }), "h:1.00;7,0.5000,1.0000,0.0000,1.0000,ff80ffff,1.00,n");
        Assert.Equal(new byte[] { 0, 128, 0, 255 }, At(picture, picture.PixelWidth / 2, picture.PixelHeight / 2));
    }

    [Fact]
    public void ARoundLayerIsCutRound()
    {
        var picture = Draw(Art(new() { ["f:7"] = Solid(8, 8, 0, 255, 0) }), "h:1.00;7,0.0000,1.0000,0.0000,1.0000,ffffffff,1.00,r");
        Assert.Equal(0, At(picture, 0, 0)[3]);
        Assert.Equal(255, At(picture, picture.PixelWidth / 2, picture.PixelHeight / 2)[3]);
    }

    [Fact]
    public void AFrostPinIsItsGlowUnderTheRingWithTheArtRoundInside()
    {
        var art = Art(new()
        {
            ["f:1"] = Solid(8, 8, 255, 255, 255), // the glow: white, colored by its layer
            ["f:2"] = Solid(8, 8, 255, 0, 0),     // the ring: blue
            ["f:3"] = Solid(8, 8, 0, 255, 0),     // the art: green
        });
        var picture = Draw(art, "h:1.25;1,0.0000,1.0000,0.0000,1.0000,ff0000e6,1.70,a;"
            + "2,0.0000,1.0000,0.0000,1.0000,ffffffff,1.00,n;3,0.0000,1.0000,0.0000,1.0000,ffffffff,0.74,r");
        int side = picture.PixelWidth, middle = side / 2, pin = (int)(side / 1.7);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, At(picture, middle, middle));                    // the art
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, At(picture, middle + (int)(pin * 0.45), middle)); // the ring past it
        var glow = At(picture, middle + (int)(pin * 0.75), middle);                                  // the glow past the pin
        Assert.True(glow[2] > 200 && glow[0] < 50 && glow[3] is > 150 and < 255, string.Join(",", glow));
    }

    [Fact]
    public void AFileInAnAddOnIsReadFromTheAddOnsFolder()
    {
        var addOns = Directory.CreateTempSubdirectory().FullName;
        var media = Directory.CreateDirectory(Path.Combine(addOns, "HandyNotes_Books", "media")).FullName;
        var (bgra, w, h) = Solid(4, 4, 0, 0, 255);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(
            System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4)));
        using (var file = File.Create(Path.Combine(media, "Book.png"))) encoder.Save(file);
        var picture = Draw(Art(new(), Path.Combine(addOns, "Questie", "Icons")),
            @"h:1.50;Interface\AddOns\HandyNotes_Books\media\Book,0.0000,1.0000,0.0000,1.0000,ffffffff,1.00,n");
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, At(picture, picture.PixelWidth / 2, picture.PixelHeight / 2));
    }

    [Theory]
    [InlineData(@"\Windows\win", null)]  // "Interface\AddOns\\Windows\win": the drive's root to Path.Combine
    [InlineData(@"HandyNotes_Books\media\Book", @"D:\Games\AddOns\HandyNotes_Books\media\Book")]
    public void AnAddOnPathStaysInTheAddOnsFolder(string path, string? full) =>
        Assert.Equal(full, QuestieArt.InAddOns(@"D:\Games\AddOns", path));

    [Theory]
    [InlineData(@"h:1.00;..\..\x,0,1,0,1,ffffffff,1,n")]     // a way out of the folder
    [InlineData(@"h:1.00;C:\x,0,1,0,1,ffffffff,1,n")]         // a drive
    [InlineData(@"h:1.00;x.blp,0,1,0,1,ffffffff,1,n")]         // a dot
    [InlineData("h:1.00;136065,0,1,0,1,ffffffff,1")]           // a field short
    [InlineData("h:1.00;136065,0,1,0,1,fffff,1,n")]            // not a color
    [InlineData("h:1.00;136065,0,1,0,1,ffffffff,1,x")]         // a way of drawing it doesn't know
    [InlineData("h:99;136065,0,1,0,1,ffffffff,1,n")]           // far too big
    [InlineData("h:1.00")]                                      // nothing to draw
    public void AReferenceItCantTrustIsRefused(string reference)
    {
        var asked = new List<string>();
        var art = new QuestieArt(@"C:\no\such\folder\Questie\Icons", r => { asked.Add(r); return Solid(4, 4, 0, 0, 255); });
        art.Townsfolk([reference]);
        Assert.Null(art.Icon(TownsfolkTests.Picture(0), Colors.White));
        Assert.Empty(asked);
    }

    [Fact]
    public void AHandyNotesPinIsSizedAsHandyNotesSizesIt()
    {
        var art = Art(new());
        art.Townsfolk(["q:mstone", "h:1.50;1,0,1,0,1,ffffffff,1.00,n",
            "h:1.25;1,0,1,0,1,ff0000e6,1.70,a;2,0,1,0,1,ffffffff,1.00,n"]);
        Assert.Equal(QuestieArt.Size(Pin.Townsfolk), art.SizeOf(TownsfolkTests.Picture(0))); // Questie's townsfolk as before
        Assert.Equal(12 * 1.5 * 0.6 / 0.7, art.SizeOf(TownsfolkTests.Picture(1)), 6);       // HandyNotes' 12 x scale
        Assert.Equal(12 * 1.25 * 1.7 * 0.6 / 0.7, art.SizeOf(TownsfolkTests.Picture(2)), 6); // and the glow past it
    }

    [Fact]
    public void QuestiesBagAndCogAreOnlyOnQuestiesPins()
    {
        var art = Art(new() { ["f:5"] = Solid(4, 4, 0, 0, 255) });
        art.Townsfolk(Enumerable.Range(0, 31).Select(i => (string?)$"f:{i}").ToList());
        Assert.NotNull(art.Icon(TownsfolkTests.Picture(5), Colors.White)); // overlay 0
        var pin = new Pin(0.5, 0.5, Pin.Townsfolk + 0, 1, 255, 255, 255, 0); // picture 30, not a bag
        Assert.Equal("f:30", art.PictureOf(pin));
    }
}
