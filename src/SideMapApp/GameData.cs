using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BLPSharp;
using DBCD.IO;
using DBCD.Providers;
using TACTSharp;

namespace SideMapApp;

/// <summary>
/// A map the game can show, and the picture built for it. Rect is where it sits on its parent map, if the game places
/// it there; Mask is a picture of its land (from its explored-area overlays), for pointing at it on its parent. A map
/// with explored-area overlays also has its art without them (Bare) and each overlay by itself, as the game's map
/// draws it: the bare art, and over it only the pieces you've explored.
/// </summary>
public sealed record MapEntry(int Id, string Name, int Parent, int Type, string Art, int Width, int Height,
    MapRect? Rect = null, string? Mask = null, string? Bare = null, List<Overlay>? Overlays = null);

/// <summary>One explored-area overlay: its picture and its place on the map's art, in pixels.</summary>
public sealed record Overlay(int X, int Y, string File);

/// <summary>Where a map sits on its parent: its edges as fractions of the parent's width and height.</summary>
public sealed record MapRect(double Left, double Top, double Right, double Bottom);

/// <summary>Every map for one game build, as saved in maps.json beside the pictures.</summary>
public sealed record MapIndex(int Format, string Build, List<MapEntry> Maps, Places? Places = null,
    Dictionary<int, Assignment>? Worlds = null);

/// <summary>
/// One row of the game's UiMapAssignment table: the stretch of a game world (MapId) a map shows, in world
/// coordinates, and where on the map (0 to 1) that stretch lands. The game's X runs north, its Y west.
/// </summary>
public sealed record Assignment(int MapId, double MinX, double MinY, double MaxX, double MaxY,
    double U0, double V0, double U1, double V1)
{
    public (double X, double Y) ToWorld(double u, double v) =>
        (MaxX - (v - V0) / (V1 - V0) * (MaxX - MinX), MaxY - (u - U0) / (U1 - U0) * (MaxY - MinY));

    public (double U, double V) ToMap(double x, double y) =>
        (U0 + (MaxY - y) / (MaxY - MinY) * (U1 - U0), V0 + (MaxX - x) / (MaxX - MinX) * (V1 - V0));

    /// <summary>
    /// Where a child map's whole picture lands on its parent: its corners through the world they both show. Null when
    /// they show no world in common (Zephras Isle has its own, so Azeroth's map doesn't place it).
    /// </summary>
    public static MapRect? RectOn(IEnumerable<Assignment> child, IEnumerable<Assignment> parent)
    {
        foreach (var c in child)
            foreach (var p in parent.Where(p => p.MapId == c.MapId))
            {
                var (cx0, cy0) = c.ToWorld(0, 0);
                var (cx1, cy1) = c.ToWorld(1, 1);
                var (left, top) = p.ToMap(cx0, cy0);
                var (right, bottom) = p.ToMap(cx1, cy1);
                return new MapRect(left, top, right, bottom);
            }
        return null;
    }
}

/// <summary>
/// Builds the map pictures from the game's own files: the map tables, every map tile, and every explored-area
/// overlay drawn in (the whole map shows, as if explored); for a zone also its art bare and each overlay by itself, to
/// draw only what you've explored. Done once per game build; the results live in
/// %LOCALAPPDATA%\SideMapApp\maps\&lt;build&gt;\.
/// </summary>
public static class GameData
{
    const string Product = "wowf"; // WoW: Forever in the launcher's .build.info
    const int Format = 6;          // what Build saves; a cache saved in another format is built again
    const int OverlayTile = 256;   // explored-area overlays come in 256-pixel tiles, placed from their offset

    // File IDs of the map tables. They stay the same from build to build.
    const uint UiMapFile = 1957206, UiMapArtFile = 1957202, UiMapArtStyleLayerFile = 1957208, UiMapArtTileFile = 1957210,
        UiMapXMapArtFile = 1957217, WorldMapOverlayFile = 1134579, WorldMapOverlayTileFile = 1957212,
        UiMapAssignmentFile = 1957219;

    static readonly Dictionary<string, uint> Tables = new()
    {
        ["UiMap"] = UiMapFile, ["UiMapArt"] = UiMapArtFile, ["UiMapArtStyleLayer"] = UiMapArtStyleLayerFile,
        ["UiMapArtTile"] = UiMapArtTileFile, ["UiMapXMapArt"] = UiMapXMapArtFile,
        ["WorldMapOverlay"] = WorldMapOverlayFile, ["WorldMapOverlayTile"] = WorldMapOverlayTileFile,
        ["UiMapAssignment"] = UiMapAssignmentFile,
        ["Map"] = 1349477, ["GroupFinderActivity"] = 974813, ["TaxiNodes"] = 1068100, ["TaxiPath"] = 1067802,
        ["TaxiPathNode"] = 1000437, ["UiTextureAtlas"] = 897470, ["UiTextureAtlasMember"] = 897532,
    };

    /// <summary>The installed Forever build, from .build.info ("1.60.1.71037").</summary>
    public static string InstalledBuild(string gamePath)
    {
        var lines = File.ReadAllLines(Path.Combine(gamePath, ".build.info"));
        var names = lines[0].Split('|').Select(h => h.Split('!')[0]).ToList();
        int product = names.IndexOf("Product"), version = names.IndexOf("Version");
        foreach (var line in lines.Skip(1))
        {
            var cells = line.Split('|');
            if (cells.Length > Math.Max(product, version) && cells[product] == Product) return cells[version];
        }
        throw new InvalidOperationException("WoW: Forever isn't in " + Path.Combine(gamePath, ".build.info"));
    }

    public static string FolderFor(string build) => Path.Combine(Settings.Folder, "maps", build);

    /// <summary>The saved maps for this build, or null when they haven't been built yet, or were built by an older app.</summary>
    public static MapIndex? Load(string build)
    {
        var path = Path.Combine(FolderFor(build), "maps.json");
        if (!File.Exists(path)) return null;
        var index = JsonSerializer.Deserialize<MapIndex>(File.ReadAllText(path));
        return index?.Format == Format ? index : null;
    }

    /// <summary>
    /// A map with explored-area overlays as the game's map draws it: its bare art and, over it, only the overlays at the
    /// places you've explored (as the addon tells them). With none heard of, the bare art. With a shade, the rest too,
    /// mixed toward the shade by its alpha.
    /// </summary>
    public static (byte[] Bgra, int W, int H) Explored(string folder, MapEntry map, IReadOnlySet<(int X, int Y)>? seen,
        Color? shade = null)
    {
        var (bgra, w, h) = OpenMapArt.Read(Path.Combine(folder, map.Bare!));
        foreach (var piece in map.Overlays ?? [])
        {
            bool known = seen?.Contains((piece.X, piece.Y)) == true;
            if (!known && shade == null) continue;
            var (pixels, pw, ph) = OpenMapArt.Read(Path.Combine(folder, piece.File));
            if (!known) Pixels.Shade(pixels, shade!.Value);
            Pixels.Draw(bgra, w, h, pixels, pw, ph, piece.X, piece.Y, blend: true);
        }
        return (bgra, w, h);
    }

    /// <summary>Builds every map picture for the installed build. Runs for a minute or so; call it off the UI thread.</summary>
    public static MapIndex Build(string gamePath, IProgress<string> progress)
    {
        string buildName = InstalledBuild(gamePath);
        string folder = FolderFor(buildName);
        Directory.CreateDirectory(folder);

        progress.Report("Opening the game files");
        var build = OpenBuild(gamePath);
        var dbcd = new DBCD.DBCD(new GameTableProvider(build), new GithubDBDProvider());
        var hotfixes = Hotfixes(gamePath);

        IEnumerable<DBCD.DBCDRow> Rows(string table)
        {
            progress.Report("Reading " + table);
            var storage = dbcd.Load(table, buildName);
            if (hotfixes != null) storage.ApplyingHotfixes(hotfixes);
            return storage.Values;
        }

        var maps = Rows("UiMap").ToList();
        var artForMap = Rows("UiMapXMapArt")
            .GroupBy(r => Int(r, "UiMapID"))
            .ToDictionary(g => g.Key, g => Int(g.OrderBy(r => Int(r, "PhaseID") == 0 ? 0 : 1).First(), "UiMapArtID"));
        var styleForArt = Rows("UiMapArt").ToDictionary(r => r.ID, r => Int(r, "UiMapArtStyleID"));
        var layerForStyle = Rows("UiMapArtStyleLayer").Where(r => Int(r, "LayerIndex") == 0)
            .GroupBy(r => Int(r, "UiMapArtStyleID")).ToDictionary(g => g.Key, g => g.First());
        var tilesForArt = Rows("UiMapArtTile").Where(r => Int(r, "LayerIndex") == 0)
            .ToLookup(r => Int(r, "UiMapArtID"));
        var overlaysForArt = Rows("WorldMapOverlay").ToLookup(r => Int(r, "UiMapArtID"));
        var tilesForOverlay = Rows("WorldMapOverlayTile").ToLookup(r => Int(r, "WorldMapOverlayID"));
        var assignments = Rows("UiMapAssignment").ToLookup(r => Int(r, "UiMapID"), r =>
        {
            double[] region = Numbers(r, "Region"), min = Numbers(r, "UiMin"), max = Numbers(r, "UiMax");
            return new Assignment(Int(r, "MapID"), region[0], region[1], region[3], region[4], min[0], min[1], max[0], max[1]);
        });

        var entries = new List<MapEntry>();
        var built = new Dictionary<int, (string File, int W, int H, string? Mask, string? Bare, List<Overlay>? Overlays)>();
        var outlines = new Dictionary<int, (byte[] Mask, int W, int H)>(); // by art: each zone's land, half size
        int done = 0;
        foreach (var map in maps)
        {
            done++;
            if (!artForMap.TryGetValue(map.ID, out int art) || !styleForArt.TryGetValue(art, out int style)
                || !layerForStyle.TryGetValue(style, out var layer))
                continue; // a map with no picture of its own, e.g. a dungeon floor this client doesn't draw

            if (!built.TryGetValue(art, out var picture))
            {
                progress.Report($"Drawing maps {done}/{maps.Count}");
                int w = Int(layer, "LayerWidth"), h = Int(layer, "LayerHeight");
                int tileW = Int(layer, "TileWidth"), tileH = Int(layer, "TileHeight");
                var canvas = new byte[w * h * 4];
                foreach (var tile in tilesForArt[art])
                {
                    var (pixels, pw, ph) = Texture(build, Int(tile, "FileDataID"));
                    Pixels.Draw(canvas, w, h, pixels, pw, ph, Int(tile, "ColIndex") * tileW, Int(tile, "RowIndex") * tileH, blend: false);
                }
                // The overlays cover the zone's land, so together they're its outline on the continent.
                byte[]? land = overlaysForArt[art].Any() ? new byte[w * h] : null;
                picture = ($"art-{art}.png", w, h, null, null, null);
                if (land != null)
                {
                    picture.Bare = $"bare-{art}.png";
                    SavePng(Path.Combine(folder, picture.Bare), canvas, w, h);
                    picture.Overlays = [];
                }
                foreach (var overlay in overlaysForArt[art])
                {
                    // By itself too, cut to its size as the game cuts its last row and column
                    int ow = Int(overlay, "TextureWidth"), oh = Int(overlay, "TextureHeight");
                    if (ow <= 0 || oh <= 0) continue; // an empty row (7 of them, no tiles): the game draws nothing
                    var alone = new byte[ow * oh * 4];
                    foreach (var tile in tilesForOverlay[overlay.ID])
                    {
                        var (pixels, pw, ph) = Texture(build, Int(tile, "FileDataID"));
                        int x = Int(overlay, "OffsetX") + Int(tile, "ColIndex") * OverlayTile;
                        int y = Int(overlay, "OffsetY") + Int(tile, "RowIndex") * OverlayTile;
                        Pixels.Draw(canvas, w, h, pixels, pw, ph, x, y, blend: true);
                        Pixels.Cover(land!, w, h, pixels, pw, ph, x, y);
                        Pixels.Draw(alone, ow, oh, pixels, pw, ph, Int(tile, "ColIndex") * OverlayTile,
                            Int(tile, "RowIndex") * OverlayTile, blend: false);
                    }
                    var piece = new Overlay(Int(overlay, "OffsetX"), Int(overlay, "OffsetY"), $"overlay-{overlay.ID}.png");
                    SavePng(Path.Combine(folder, piece.File), alone, ow, oh);
                    picture.Overlays!.Add(piece);
                }
                SavePng(Path.Combine(folder, picture.File), canvas, w, h);
                if (land != null)
                {
                    // Half size is plenty to point at; growing it a little closes the gaps between overlays.
                    var (small, sw, sh) = Pixels.Halve(land, w, h);
                    small = Pixels.Grow(small, sw, sh, 3);
                    outlines[art] = (small, sw, sh);
                    picture.Mask = $"mask-{art}.png";
                    SavePng(Path.Combine(folder, picture.Mask), Pixels.White(small), sw, sh);
                }
                built[art] = picture;
            }
            int parent = Int(map, "ParentUiMapID");
            entries.Add(new MapEntry(map.ID, (string)map["Name_lang"], parent, Int(map, "Type"),
                picture.File, picture.W, picture.H, Assignment.RectOn(assignments[map.ID], assignments[parent]),
                picture.Mask, picture.Bare, picture.Overlays));
        }

        // Dungeon entrances, boats and zeppelins, from the game's tables; and the game's named pictures (atlases), for the
        // pins that use them. A failure here costs only these: the maps stand.
        Places places = Places.None;
        try
        {
            progress.Report("Finding dungeons, boats and zeppelins");
            var types = maps.ToDictionary(m => m.ID, m => Int(m, "Type"));
            var stretches = assignments.SelectMany(g => g.Select(a => new PlacesBuilder.Stretch(g.Key, types.GetValueOrDefault(g.Key), a)))
                .ToList();
            var instanceMaps = Rows("Map").Where(r => Int(r, "InstanceType") is 1 or 2).ToList();
            var mapRows = instanceMaps
                .Where(r => Int(r, "CorpseMapID") is 0 or 1)
                .Select(r =>
                {
                    double[] corpse = Numbers(r, "Corpse");
                    return new PlacesBuilder.MapRow(r.ID, (string)r["MapName_lang"], Int(r, "InstanceType") == 2,
                        Int(r, "CorpseMapID"), corpse[0], corpse[1]);
                }).ToList();
            var activities = Rows("GroupFinderActivity")
                .Where(r => Int(r, "GroupFinderCategoryID") is 2 or 114 && Int(r, "MinLevel") > 0)
                .Select(r => new PlacesBuilder.Activity(Int(r, "MapID"), Int(r, "GroupFinderCategoryID") == 114,
                    (string)r["FullName_lang"], Int(r, "MinLevel"), Int(r, "MaxLevelSuggestion")))
                .ToList();
            var nodeNames = Rows("TaxiNodes").ToDictionary(r => r.ID, r => (string)r["Name_lang"]);
            var paths = Rows("TaxiPath").Select(r => (r.ID, Int(r, "FromTaxiNode"), Int(r, "ToTaxiNode"))).ToList();
            var points = Rows("TaxiPathNode").Select(r =>
            {
                double[] at = Numbers(r, "Loc");
                return new PlacesBuilder.PathPoint(Int(r, "PathID"), Int(r, "NodeIndex"), Int(r, "ContinentID"),
                    at[0], at[1], at[2], Int(r, "Delay"));
            }).ToList();
            // A map's land at a point, or within a few pixels of it: a dock stands on the shore. Null with no outline.
            bool? Land(int map, double u, double v)
            {
                if (!artForMap.TryGetValue(map, out int art) || !outlines.TryGetValue(art, out var outline)) return null;
                int px = (int)(u * outline.W), py = (int)(v * outline.H);
                for (int dy = -6; dy <= 6; dy++)
                    for (int dx = -6; dx <= 6; dx++)
                    {
                        int x = px + dx, y = py + dy;
                        if (x >= 0 && y >= 0 && x < outline.W && y < outline.H && outline.Mask[y * outline.W + x] > 64) return true;
                    }
                return false;
            }
            var docks = PlacesBuilder.Transports(nodeNames, paths, points, stretches, Land);
            var catalog = PlacesBuilder.Catalog(
                instanceMaps.Select(r => (r.ID, (string)r["MapName_lang"], Int(r, "InstanceType") == 2)), activities);
            places = new Places(PlacesBuilder.Entrances(mapRows, activities, stretches, Land), docks, catalog);

            progress.Report("Listing the game's pictures");
            var sheets = Rows("UiTextureAtlas").ToDictionary(r => r.ID,
                r => (File: Int(r, "FileDataID"), W: Int(r, "AtlasWidth"), H: Int(r, "AtlasHeight")));
            using var atlases = new StreamWriter(Path.Combine(folder, "atlases.txt"));
            foreach (var m in Rows("UiTextureAtlasMember"))
                if (sheets.TryGetValue(Int(m, "UiTextureAtlasID"), out var sheet) && m["CommittedName"] is string name && name != "")
                    atlases.WriteLine(string.Join('\t', name.ToLowerInvariant(), sheet.File, sheet.W, sheet.H,
                        Int(m, "CommittedLeft"), Int(m, "CommittedTop"), Int(m, "CommittedRight"), Int(m, "CommittedBottom")));
        }
        catch (Exception e)
        {
            Settings.LogError(e);
        }

        // Each continent's stretch of its world, for placing the game's minimap tiles on it
        var worlds = entries.Where(e => e.Type == 2 && assignments[e.Id].Any())
            .ToDictionary(e => e.Id, e => assignments[e.Id].First());
        var index = new MapIndex(Format, buildName, entries, places, worlds);
        File.WriteAllText(Path.Combine(folder, "maps.json"), JsonSerializer.Serialize(index));
        return index;
    }

    // Opens the local install without asking Blizzard's version service, which TACTSharp's LoadLocal does.
    internal static BuildInstance OpenBuild(string gamePath)
    {
        var build = new BuildInstance();
        build.Settings.Product = Product;
        build.Settings.BaseDir = gamePath;
        build.Settings.CacheDir = Path.Combine(Settings.Folder, "tact-cache");
        build.Settings.ListfileFallback = false; // files are opened by ID, never by name
        var info = new BuildInfo(Path.Combine(gamePath, ".build.info"), build.Settings, build.cdn);
        var entry = info.Entries.First(e => e.Product == Product);
        if (!string.IsNullOrEmpty(entry.Armadillo)) build.cdn.ArmadilloKeyName = entry.Armadillo;
        if (string.IsNullOrEmpty(build.cdn.ProductDirectory)) build.cdn.ProductDirectory = entry.CDNPath;
        build.LoadConfigs(entry.BuildConfig, entry.CDNConfig);
        build.Load();
        return build;
    }

    /// <summary>One of the game's files by its path ("Fonts\FRIZQT__.TTF"), looked up by the path's hash; null when there's none.</summary>
    internal static byte[]? GameFile(BuildInstance build, string path)
    {
        var entries = build.Root!.GetEntriesByLookup(new Jenkins96().ComputeHash(path));
        return entries.Count > 0 ? build.OpenFileByFDID(entries[0].fileDataID) : null;
    }

    // Forever's own fixes to the tables. The game keeps the file open, so read a copy.
    static HotfixReader? Hotfixes(string gamePath)
    {
        var path = Path.Combine(gamePath, "_forever_", "Cache", "ADB", "enUS", "DBCache.bin");
        if (!File.Exists(path)) return null;
        var copy = Path.Combine(Path.GetTempPath(), "SideMapApp-DBCache.bin");
        using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var target = File.Create(copy))
            source.CopyTo(target);
        return new HotfixReader(copy);
    }

    static (byte[] Pixels, int W, int H) Texture(BuildInstance build, int fileId)
    {
        using var stream = new MemoryStream(build.OpenFileByFDID((uint)fileId));
        var blp = new BLPFile(stream);
        var pixels = blp.GetPixels(0, out int w, out int h);
        return (pixels, w, h);
    }

    internal static void SavePng(string path, byte[] bgra, int w, int h)
    {
        var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    static int Int(DBCD.DBCDRow row, string field) => Convert.ToInt32(row[field]);

    // An array column (DBCD hands these over as an Array of the column's type).
    static double[] Numbers(DBCD.DBCDRow row, string field) =>
        ((Array)row[field]).Cast<object>().Select(Convert.ToDouble).ToArray();

    /// <summary>Hands DBCD the map tables out of the game files, by file ID.</summary>
    sealed class GameTableProvider(BuildInstance build) : IDBCProvider
    {
        public Stream StreamForTableName(string tableName, string build1) =>
            new MemoryStream(build.OpenFileByFDID(Tables[tableName]));
    }
}

/// <summary>Draws one picture onto another, both BGRA, clipped to the target.</summary>
public static class Pixels
{
    /// <param name="blend">Mix by the source's alpha (overlays); otherwise copy it over (base tiles).</param>
    public static void Draw(byte[] target, int tw, int th, byte[] source, int sw, int sh, int x, int y, bool blend)
    {
        for (int row = Math.Max(0, -y); row < sh && y + row < th; row++)
        {
            for (int col = Math.Max(0, -x); col < sw && x + col < tw; col++)
            {
                int s = (row * sw + col) * 4, t = ((y + row) * tw + x + col) * 4;
                if (!blend)
                {
                    Buffer.BlockCopy(source, s, target, t, 4);
                    continue;
                }
                // Over what's there by its own alpha too: over nothing, a soft edge keeps its color
                int a = source[s + 3], under = target[t + 3] * (255 - a), alpha = a * 255 + under;
                if (alpha == 0) continue;
                for (int c = 0; c < 3; c++)
                    target[t + c] = (byte)((source[s + c] * a * 255 + target[t + c] * under + alpha / 2) / alpha);
                target[t + 3] = (byte)((alpha + 127) / 255);
            }
        }
    }

    /// <summary>Mixes each pixel's color toward a shade by the shade's alpha; the pixel's own alpha stays.</summary>
    public static void Shade(byte[] bgra, Color shade)
    {
        int a = shade.A;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = (byte)((bgra[i] * (255 - a) + shade.B * a + 127) / 255);
            bgra[i + 1] = (byte)((bgra[i + 1] * (255 - a) + shade.G * a + 127) / 255);
            bgra[i + 2] = (byte)((bgra[i + 2] * (255 - a) + shade.R * a + 127) / 255);
        }
    }

    /// <summary>Takes a picture's alpha into a mask (one byte a pixel), keeping the stronger of the two.</summary>
    public static void Cover(byte[] mask, int tw, int th, byte[] source, int sw, int sh, int x, int y)
    {
        for (int row = Math.Max(0, -y); row < sh && y + row < th; row++)
            for (int col = Math.Max(0, -x); col < sw && x + col < tw; col++)
            {
                int t = (y + row) * tw + x + col;
                mask[t] = Math.Max(mask[t], source[(row * sw + col) * 4 + 3]);
            }
    }

    /// <summary>A mask at half the size each way, each pixel the strongest of the four it stands for.</summary>
    public static (byte[] Mask, int W, int H) Halve(byte[] mask, int w, int h)
    {
        int hw = (w + 1) / 2, hh = (h + 1) / 2;
        var half = new byte[hw * hh];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int t = y / 2 * hw + x / 2;
                half[t] = Math.Max(half[t], mask[y * w + x]);
            }
        return (half, hw, hh);
    }

    /// <summary>A mask grown outward by this many pixels: each pixel the strongest within that distance, across and down.</summary>
    public static byte[] Grow(byte[] mask, int w, int h, int by)
    {
        var across = new byte[mask.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                byte most = 0;
                for (int k = Math.Max(0, x - by); k <= Math.Min(w - 1, x + by); k++) most = Math.Max(most, mask[y * w + k]);
                across[y * w + x] = most;
            }
        var grown = new byte[mask.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                byte most = 0;
                for (int k = Math.Max(0, y - by); k <= Math.Min(h - 1, y + by); k++) most = Math.Max(most, across[k * w + x]);
                grown[y * w + x] = most;
            }
        return grown;
    }

    /// <summary>A mask as a white picture (BGRA) whose alpha is the mask.</summary>
    public static byte[] White(byte[] mask)
    {
        var bgra = new byte[mask.Length * 4];
        for (int i = 0; i < mask.Length; i++)
        {
            bgra[i * 4] = bgra[i * 4 + 1] = bgra[i * 4 + 2] = 255;
            bgra[i * 4 + 3] = mask[i];
        }
        return bgra;
    }
}
