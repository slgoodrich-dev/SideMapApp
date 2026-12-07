using System.IO;
using System.Windows;
using SideMapApp;
using Xunit;

public class OpenMapArtTests
{
    // The shape of OpenMap's Data/Forever/ZoneArt.lua, comments (with numbers in them) and all.
    const string Sample = """
        ns.MapZoneArt = {
        	px = 16, size = 512, step = 510,   -- px per world unit; a tile's px
        	desaturate = 0, colorMatch = 1,
        	tiles = {   -- i * 256 + j: column i, row j
        		770, 1026,
        		1282,
        	},
        }
        """;

    [Fact]
    public void ReadsTheLayoutButNotTheComments()
    {
        var layout = OpenMapArt.Layout.Read(Sample)!;
        Assert.Equal((16.0, 512, 510), (layout.Px, layout.Size, layout.Step));
        Assert.Equal([770, 1026, 1282], layout.Keys); // not the 256 in the comment
    }

    [Fact]
    public void ALayoutItDoesNotKnowIsNone()
    {
        Assert.Null(OpenMapArt.Layout.Read("ns.MapZoneArt = { }"));
        Assert.Null(OpenMapArt.Layout.Read(Sample.Replace("size = 512", "size = 520"))); // edges it wouldn't cut right
    }

    [Fact]
    public void ReadsTheCitiesBannersButNotTheOtherLists()
    {
        const string banners = """
            ns.MapBanners = {
            	[1454] = { 1411, 276, 7, 512, 128 },   -- Orgrimmar
            	[1458] = { 1420, 484, 484, 512, 64 },   -- Undercity
            }

            ns.MapBannerHoles = {
            	[1411] = true,   -- (Orgrimmar's banner)
            }
            """;
        var read = OpenMapArt.ReadBanners(banners);
        Assert.Equal([new OpenMapArt.Banner(1454, 1411, 276, 7, 512, 128), new OpenMapArt.Banner(1458, 1420, 484, 484, 512, 64)], read);
        Assert.Empty(OpenMapArt.ReadBanners("ns.Other = { }"));
    }

    [Fact]
    public void ReadsTheZonesLevelsFishingFogAndMinimap()
    {
        Assert.Equal([1, 10], OpenMapArt.ReadLevels("ns.MapLevels = {\n\t[1411] = { 1, 10 },   -- Durotar\n}")[1411]);
        Assert.Equal(-70, OpenMapArt.ReadFishing("ns.MapFishing = {\n\t[1420] = -70,   -- Tirisfal\n}")[1420]);
        var fog = OpenMapArt.ReadFog("ns.MapFog = {\n\t[1411] = { [\"128:128:464:33\"] = { 1, 64, 64, 64, 64 }, " +
            "[\"512:256:244:0\"] = { 11, 256, 128, 256, 128 } },   -- Durotar\n}");
        Assert.Equal([new FogPiece("128:128:464:33", 1, 64, 64, 64, 64), new FogPiece("512:256:244:0", 11, 256, 128, 256, 128)], fog[1411]);
        var minimap = OpenMapArt.ReadMinimap("ns.MapMinimap = {\n\t[0] = {\n\t\t[1526] = 5313057, [1527] = 5313059,\n\t},\n" +
            "\t[1] = {\n\t\t[2588] = 204795,\n\t},\n}");
        Assert.Equal(5313059, minimap[0][1527]);
        Assert.Equal(204795, minimap[1][2588]);
    }

    [Fact]
    public void ReadsTheExploredPiecesOnceAllHaveCome()
    {
        var read = OpenMapArt.ReadExplored(["1411 3k.3k.cw.x e8.74.6s.0", "1412", "1411 2s.2s.0.0"])!;
        Assert.Equal([(464, 33), (244, 0), (0, 0)], read[1411]); // a zone over two tips
        Assert.Empty(read[1412]);                                // none explored
        Assert.Null(OpenMapArt.ReadExplored(["1411", null]));    // one still on its way
    }

    // Kalimdor's stretch of world, as the game's UiMapAssignment has it.
    static readonly Assignment Kalimdor = new(1, -11733.3, -19733.21, 12799.9, 17066.6, 0, 0, 1, 1);

    [Fact]
    public void FindsTheMinimapTileUnderAPlace()
    {
        // Orgrimmar's gate is at world X 1630, Y -4400: tile 40 east, 28 south (OpenMap's list has 40 * 64 + 28)
        var (u, v) = Kalimdor.ToMap(1630, -4400);
        Assert.Equal((40, 40, 28, 28), OpenMapClose.TileRange(Kalimdor, new Rect(u, v, 1e-6, 1e-6)));
        var tile = OpenMapArt.MinimapTileOn(Kalimdor, 40, 28);
        Assert.True(tile.Contains(u, v));
        Assert.Equal(1600.0 / 3 / (17066.6 + 19733.21), tile.Width, 9); // a tile's share of the continent's width
    }

    [Fact]
    public void HalvingMixesByAlphaSoEdgesDoNotDarken()
    {
        // One solid red pixel among three clear black ones.
        byte[] four = [0, 0, 255, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        var half = OpenMapArt.Halve(four, 2, 2);
        Assert.Equal(new byte[] { 0, 0, 255, 64 }, half); // still red, a quarter there
    }

    // Tiles of 510 px at 16 px a unit on a 1002 x 668 world: 31.875 units a tile at the finest level.
    static readonly OpenMapArt Art = new("x", 16, 510, ["0_10_10.blp", "0_11_10.blp", "2_2_2.png", "2_3_2.png"]);

    [Fact]
    public void AZoneFillingTheScreenGetsTheFinestTiles()
    {
        // A view 226 units across (the Barrens) on a 2000 px window: 8.8 screen px a unit, under the tiles' 16.
        var view = new Rect(10 * 31.875 / 1002, 10 * 31.875 / 668, 226 / 1002.0, 150 / 668.0);
        var (level, tiles) = Art.InView(view, 2000, 1002, 668);
        Assert.Equal(0, level);
        Assert.Equal([(10, 10), (11, 10)], tiles); // only the ones there are
    }

    [Fact]
    public void AContinentGetsSmallerTiles()
    {
        // 821 units across (Kalimdor) on 2000 px: 2.4 px a unit, so a quarter of the finest (4 px a unit).
        var (level, tiles) = Art.InView(new Rect(0, 0, 821 / 1002.0, 0.8), 2000, 1002, 668);
        Assert.Equal(2, level);
        Assert.Equal([(2, 2), (3, 2)], tiles);
    }

    [Fact]
    public void ATileKnowsWhereItLies()
    {
        var box = Art.Box(1, 3, 2, 1002, 668); // level 1: 63.75 units a tile
        Assert.Equal(3 * 63.75 / 1002, box.X, 9);
        Assert.Equal(2 * 63.75 / 668, box.Y, 9);
        Assert.Equal(63.75 / 1002, box.Width, 9);
    }

    // Copies the installed OpenMap's tiles into a temporary folder. Slow, so it only runs when SIDEMAP_GAME_TEST is set.
    [Fact]
    public void CopiesTheInstalledTilesWithSmallerLevels()
    {
        if (Environment.GetEnvironmentVariable("SIDEMAP_GAME_TEST") != "1") return;
        const string addOns = @"D:\World of Warcraft\_forever_\Interface\AddOns";
        var layout = OpenMapArt.Layout.Read(File.ReadAllText(Path.Combine(addOns, OpenMapArt.LayoutFile)))!;
        var maps = Directory.CreateTempSubdirectory().FullName;
        var art = OpenMapArt.Open(addOns, maps)!;
        var copied = Directory.GetFiles(Path.Combine(maps, "openmap"));
        Assert.Equal(layout.Keys.Count, copied.Count(f => Path.GetFileName(f).StartsWith("0_")));
        Assert.Contains(copied, f => Path.GetFileName(f).StartsWith($"{OpenMapArt.Levels - 1}_"));
        int key = layout.Keys[0];
        var (_, w, h) = OpenMapArt.Read(art.File(0, key / 256, key % 256)!);
        Assert.Equal((510, 510), (w, h)); // the edge px cut off
        Assert.Contains(art.Banners, b => b.City == 1458);  // Undercity's, over the patch in Tirisfal's tiles
        Assert.Contains(1456, art.CityMasks);                // Thunder Bluff cut to its plan
        Assert.Equal([1, 10], art.ZoneLevels[1411]);         // Durotar
        Assert.True(art.Fog[1411].Count > 5);
        Assert.True(art.FogPicture(1411, art.Fog[1411][0], System.Windows.Media.Colors.Black).PixelWidth > 0);
        Assert.Equal(208332, art.Minimap[1][40 * 64 + 28]); // Orgrimmar's gate, in Kalimdor's list
        Assert.True(art.CityMask(1456).W > 0);
        Assert.All(art.Banners, b => Assert.True(art.BannerPicture(b.City).W > 0));
        Assert.Null(Record.Exception(() => OpenMapArt.Open(addOns, maps))); // the second time: the copy as it is
    }
}

public class HolderTests
{
    // Kalimdor with Durotar, Orgrimmar in it, and a smaller zone whose box overlaps Orgrimmar's without land there.
    static readonly MapTree Tree = new(
    [
        new MapEntry(1414, "Kalimdor", 947, 2, "k", 1002, 668),
        new MapEntry(1411, "Durotar", 1414, 3, "d", 1002, 668, new MapRect(0.58, 0.35, 0.72, 0.6), "mask-d"),
        new MapEntry(1413, "The Barrens", 1414, 3, "b", 1002, 668, new MapRect(0.60, 0.30, 0.70, 0.45), "mask-b"),
        new MapEntry(1454, "Orgrimmar", 1414, 3, "o", 1002, 668, new MapRect(0.62, 0.36, 0.66, 0.40)),
    ]);

    // Durotar's land is its box's right 70%; the Barrens' its left 30%.
    static bool? Land(MapEntry map, double x, double y) => map.Id switch { 1411 => x > 0.3, 1413 => x < 0.3, _ => null };

    [Fact]
    public void ZoomingOutOfACityLandsOnItsZoneNotTheZoneWhoseBoxOverlaps() =>
        Assert.Equal("Durotar", Tree.Holder(1414, 0.64, 0.38, 0.05, Land, c => c.Id != 1454)?.Name);

    [Fact]
    public void ZoomingInOnAContinentFindsTheZoneOnceItFillsTheView()
    {
        Assert.Null(Tree.Holder(1414, 0.65, 0.5, 0.2, Land));                 // the view's wider than Durotar
        Assert.Equal("Durotar", Tree.Holder(1414, 0.65, 0.5, 0.13, Land)?.Name);
        Assert.Equal("Orgrimmar", Tree.Holder(1414, 0.64, 0.38, 0.03, Land)?.Name); // the city, smallest
    }

    [Fact]
    public void OnTheSeaThereIsNoneToZoomInto() => Assert.Null(Tree.Holder(1414, 0.9, 0.9, 0.01, Land));
}

public class CrossContinentTests
{
    // Azeroth with its two continents, whose boxes on it overlap, as the game's do.
    static readonly MapTree Tree = new(
    [
        new MapEntry(947, "Azeroth", 0, 1, "a", 1002, 668),
        new MapEntry(1414, "Kalimdor", 947, 2, "k", 1002, 668, new MapRect(-0.19, 0.07, 0.63, 0.89)),
        new MapEntry(1415, "Eastern Kingdoms", 947, 2, "e", 1002, 668, new MapRect(0.37, 0.08, 1.16, 0.87)),
        new MapEntry(1411, "Durotar", 1414, 3, "d", 1002, 668, new MapRect(0.58, 0.35, 0.72, 0.6)),
    ]);

    [Fact]
    public void APlaceInKalimdorIsNotInTheEasternKingdomsSea() =>
        Assert.Null(Tree.Convert(1411, 1415, 0.5, 0.5)); // up to Azeroth, it would land in the overlap

    [Fact]
    public void ItStillShowsOnAzeroth() => Assert.NotNull(Tree.Convert(1411, 947, 0.5, 0.5));
}
