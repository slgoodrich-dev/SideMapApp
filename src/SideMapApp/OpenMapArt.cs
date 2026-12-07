using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BLPSharp;

namespace SideMapApp;

/// <summary>
/// OpenMap's stitched zone art (OpenMap, MIT): every zone's map blended into its neighbours and laid over Azeroth's
/// map in square tiles. The finished tiles are copied once from OpenMap's install into the app's own folder, with
/// smaller copies for zoomed-out views, so the app keeps them whatever happens to OpenMap later. Only the tiles are
/// used, not the tools that made them.
/// </summary>
public sealed class OpenMapArt
{
    /// <summary>OpenMap's tiles (English: the lettering's language), and the file that lays them out, under AddOns.</summary>
    public const string TileFolder = @"OpenMap\Media\Textures\Forever\MapZones", LayoutFile = @"OpenMap\Data\Forever\ZoneArt.lua";
    const string Toc = @"OpenMap\OpenMap.toc";
    // The cities' name banners: OpenMap takes them off the zones' art (so the tiles have a patch there) and draws them
    // over the tiles.
    const string BannerFolder = @"OpenMap\Media\Textures\Forever\MapBanner", BannerFile = @"OpenMap\Data\Forever\Banners.lua";
    // The outlines OpenMap cuts some cities' own maps down to (the city's plan and its name), by city map ID.
    const string CityMaskFolder = @"OpenMap\Media\Textures\Forever\MapCityMask";

    /// <summary>A city's name banner, on its zone's art at (X, Y) in the art's px, W by H.</summary>
    public sealed record Banner(int City, int Zone, int X, int Y, int W, int H);

    /// <summary>Reads OpenMap's Banners.lua: its ns.MapBanners entries.</summary>
    public static List<Banner> ReadBanners(string lua)
    {
        var block = Regex.Match(lua, @"ns\.MapBanners\s*=\s*\{(.*?)\n\}", RegexOptions.Singleline);
        if (!block.Success) return [];
        return Regex.Matches(block.Groups[1].Value, @"\[(\d+)\]\s*=\s*\{\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*\}")
            .Select(m => new Banner(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value),
                int.Parse(m.Groups[4].Value), int.Parse(m.Groups[5].Value), int.Parse(m.Groups[6].Value)))
            .ToList();
    }

    /// <summary>Levels of detail: a tile of each is four of the level before, halved.</summary>
    public const int Levels = 6;

    // What the copy holds: one made by an app that copied less (no city outlines, say) is made again.
    const int CopyFormat = 6;

    // OpenMap's textures for the ground under the tiles (the sea chart, the sea, the world and continent art, the land),
    // the minimap's (its land masks, its smaller copies, the gaps' masks) and the caves' (their masks, the minimap's
    // pictures it mends), copied as they are under tex\, by their path under this folder.
    const string TextureRoot = @"OpenMap\Media\Textures\Forever";
    static readonly string[] GroundFolders =
        ["MapArt", "MapBackLand", "MapSeaMask", "MapSeaOpen", "MapSeaCoast", "MapSeaOut", "MapSeaField", "MapLand", "MapCoast",
         "MapGapLand", "MapChart", "MapMiniLand", "MapMiniLOD", "MapGapMask", "MapCave", "MapCaveMend"];
    static readonly string[] GroundFiles =
        ["MapSeaFieldOut.tga", "MapSeaDark.tga", "MapSeaLight.tga", "MapHatch.tga", "MapGrain.tga", "MapPaper.tga", "MapTooth.tga",
         "MapFeather.tga", "MapFeatherWide.tga", "MapFeatherThin.tga", "MapFeatherRound.tga"];

    /// <summary>
    /// How OpenMap lays its tiles out: px per world unit (a pixel of Azeroth's map), a tile file's px, the px of it
    /// that are its own (the one each side beyond is its neighbour's edge), and the tiles there are, as column * 256 + row.
    /// </summary>
    public sealed record Layout(double Px, int Size, int Step, List<int> Keys)
    {
        /// <summary>Reads OpenMap's ZoneArt.lua; null when it isn't laid out the way this app knows.</summary>
        public static Layout? Read(string lua)
        {
            lua = Regex.Replace(lua, @"--[^\n]*", ""); // comments hold numbers too
            var numbers = Regex.Match(lua, @"\bpx\s*=\s*([\d.]+)\s*,\s*size\s*=\s*(\d+)\s*,\s*step\s*=\s*(\d+)");
            var list = Regex.Match(lua, @"\btiles\s*=\s*\{([^}]*)\}");
            if (!numbers.Success || !list.Success) return null;
            double px = double.Parse(numbers.Groups[1].Value, CultureInfo.InvariantCulture);
            int size = int.Parse(numbers.Groups[2].Value), step = int.Parse(numbers.Groups[3].Value);
            var keys = Regex.Matches(list.Groups[1].Value, @"\d+").Select(m => int.Parse(m.Value)).Distinct().ToList();
            // One edge px each side is what the reader cuts off.
            return keys.Count > 0 && px > 0 && step > 0 && size - step == 2 ? new Layout(px, size, step, keys) : null;
        }
    }

    readonly string folder;
    readonly HashSet<string> files;

    /// <summary>World px per world unit at the finest level.</summary>
    public double Px { get; }

    /// <summary>A tile's px, at every level.</summary>
    public int Step { get; }

    /// <summary>The cities' name banners copied, to draw over the tiles.</summary>
    public IReadOnlyList<Banner> Banners { get; }

    /// <summary>The cities whose own maps have an outline to cut them down to.</summary>
    public IReadOnlySet<int> CityMasks { get; }

    /// <summary>Zones' level ranges, by map ID (cities and some of Forever's own have none).</summary>
    public IReadOnlyDictionary<int, int[]> ZoneLevels { get; }

    /// <summary>Zones' base fishing levels, by map ID: every cast lands from base + 95.</summary>
    public IReadOnlyDictionary<int, int> Fishing { get; }

    /// <summary>Each zone's fog pieces, by map ID.</summary>
    public IReadOnlyDictionary<int, List<FogPiece>> Fog { get; }

    /// <summary>The game's minimap tiles by world map (0 the Eastern Kingdoms, 1 Kalimdor): x * 64 + y = file ID.</summary>
    public IReadOnlyDictionary<int, Dictionary<int, int>> Minimap { get; }

    public OpenMapArt(string folder, double px, int step, IEnumerable<string> files)
        : this(folder, new SavedLayout("", px, step, files.ToList())) { }

    public OpenMapArt(string folder, SavedLayout saved)
    {
        this.folder = folder;
        Px = saved.Px;
        Step = saved.Step;
        files = saved.Files.ToHashSet();
        Banners = saved.Banners ?? [];
        CityMasks = (saved.CityMasks ?? []).ToHashSet();
        ZoneLevels = saved.Levels ?? [];
        Fishing = saved.Fishing ?? [];
        Fog = saved.Fog ?? [];
        Minimap = saved.Minimap ?? [];
    }

    /// <summary>A fog piece's picture, the part that covers the piece, in a color: its alpha is the fog's.</summary>
    public BitmapSource FogPicture(int zone, FogPiece piece, Color color)
    {
        using var stream = System.IO.File.OpenRead(Path.Combine(folder, $"fog_{zone}_{piece.N}.blp"));
        var pixels = new BLPFile(stream).GetPixels(0, out int w, out _);
        int uw = Math.Min(piece.UsedW, w), uh = piece.UsedH;
        var used = new byte[uw * uh * 4];
        for (int y = 0; y < uh; y++)
            for (int x = 0; x < uw; x++)
            {
                int s = (y * w + x) * 4, t = (y * uw + x) * 4;
                (used[t], used[t + 1], used[t + 2], used[t + 3]) = (color.B, color.G, color.R, pixels[s + 3]);
            }
        var image = BitmapSource.Create(uw, uh, 96, 96, PixelFormats.Bgra32, null, used, uw * 4);
        image.Freeze();
        return image;
    }

    /// <summary>A city's outline, BGRA (its alpha is the outline), over the city's whole map.</summary>
    public (byte[] Bgra, int W, int H) CityMask(int city) =>
        Tga.Read(System.IO.File.ReadAllBytes(Path.Combine(folder, $"citymask_{city}.tga")));

    /// <summary>A city's banner picture, BGRA.</summary>
    public (byte[] Bgra, int W, int H) BannerPicture(int city) =>
        Tga.Read(System.IO.File.ReadAllBytes(Path.Combine(folder, $"banner_{city}.tga")));

    static string Name(int level, int i, int j) => level == 0 ? $"0_{i}_{j}.blp" : $"{level}_{i}_{j}.png";

    /// <summary>The file for a tile, or null when there's no art there.</summary>
    public string? File(int level, int i, int j)
    {
        var name = Name(level, i, j);
        return files.Contains(name) ? Path.Combine(folder, name) : null;
    }

    /// <summary>
    /// The copy in <paramref name="mapsFolder"/>, made first, or made again, when OpenMap's install has tiles it hasn't.
    /// Null when there's neither. Takes a while the first time; call it off the UI thread, on an STA one (WPF's encoder).
    /// </summary>
    public static OpenMapArt? Open(string addOns, string mapsFolder, IProgress<string>? progress = null)
    {
        string copy = Path.Combine(mapsFolder, "openmap");
        var saved = ReadSaved(copy);
        string layoutPath = Path.Combine(addOns, LayoutFile);
        if (System.IO.File.Exists(layoutPath))
        {
            string text = System.IO.File.ReadAllText(layoutPath);
            string toc = Path.Combine(addOns, Toc);
            string version = System.IO.File.Exists(toc)
                ? System.IO.File.ReadLines(toc).FirstOrDefault(l => l.StartsWith("## Version")) ?? "" : "";
            var data = DataFiles.ToDictionary(f => f, f => ReadText(Path.Combine(addOns, f)));
            string source = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
                $"copy {CopyFormat}\n{version}\n{text}\n" + string.Join("\n", data.Values))));
            if (saved?.Source != source && Layout.Read(text) is { } layout)
            {
                progress?.Report("Copying OpenMap's map art");
                saved = Copy(addOns, layout, data, copy, source) ?? saved;
            }
        }
        return saved == null ? null : new OpenMapArt(copy, saved);
    }

    // OpenMap's data files the copy reads besides the tile layout: the cities' banners, the zones' levels and fishing,
    // the fog pieces, the minimap's tiles; and those the ground reads, kept whole under data\: the sea chart's layout,
    // the gaps between zones, the hand-cleaned world and continent art, the continents' and seas' names, the minimap's
    // smaller copies and the zones' colours, the caves' maps and the minimap's pictures of them.
    const string LevelFile = @"OpenMap\Data\Forever\Levels.lua", FishingFile = @"OpenMap\Data\Forever\Fishing.lua",
        FogFile = @"OpenMap\Data\Forever\Fog.lua", FogFolder = @"OpenMap\Media\Textures\Forever\MapFog",
        MinimapFile = @"OpenMap\Data\Forever\Minimap.lua", CavesFile = @"OpenMap\Data\Forever\Caves.lua";
    static readonly string[] GroundData =
        [@"OpenMap\Data\Forever\Chart.lua", @"OpenMap\Data\Forever\Gaps.lua", @"OpenMap\Data\Forever\ArtEdits.lua",
         @"OpenMap\Data\Forever\Labels.lua", @"OpenMap\Data\Forever\MinimapLOD.lua", @"OpenMap\Data\Forever\Tones.lua",
         CavesFile, @"OpenMap\Data\Forever\CaveMinimap.lua"];
    static readonly string[] DataFiles = [BannerFile, LevelFile, FishingFile, FogFile, MinimapFile, .. GroundData];

    /// <summary>One of OpenMap's ground data files as copied ("Chart.lua"), or "" when the copy has none.</summary>
    public string Data(string file) => ReadText(Path.Combine(folder, "data", file));

    /// <summary>The path of one of OpenMap's ground textures as copied ("MapSeaField\947.tga"), or null.</summary>
    public string? TexturePath(string file)
    {
        string path = Path.Combine(folder, "tex", file);
        return System.IO.File.Exists(path) ? path : null;
    }

    /// <summary>One of OpenMap's ground textures as copied (TGA or BLP), top-down BGRA.</summary>
    public (byte[] Bgra, int W, int H) Texture(string file)
    {
        string path = TexturePath(file) ?? throw new FileNotFoundException("Not in OpenMap's copy", file);
        if (path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)) return Tga.Read(System.IO.File.ReadAllBytes(path));
        using var stream = System.IO.File.OpenRead(path);
        var pixels = new BLPFile(stream).GetPixels(0, out int w, out int h);
        return (pixels, w, h);
    }

    static string ReadText(string path) => System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : "";

    /// <summary>Zone level ranges: ns.MapLevels' [map] = { min, max }.</summary>
    public static Dictionary<int, int[]> ReadLevels(string lua) =>
        Regex.Matches(Block(lua, "MapLevels"), @"\[(\d+)\]\s*=\s*\{\s*(\d+)\s*,\s*(\d+)\s*\}")
            .ToDictionary(m => int.Parse(m.Groups[1].Value), m => new[] { int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value) });

    /// <summary>Zones' base fishing levels: ns.MapFishing's [map] = base (a cast always lands from base + 95).</summary>
    public static Dictionary<int, int> ReadFishing(string lua) =>
        Regex.Matches(Block(lua, "MapFishing"), @"\[(\d+)\]\s*=\s*(-?\d+)")
            .ToDictionary(m => int.Parse(m.Groups[1].Value), m => int.Parse(m.Groups[2].Value));

    /// <summary>
    /// The fog pieces: ns.MapFog's [map] = { ["w:h:x:y"] = { n, px used across, down, file width, height } }, one zone
    /// a line.
    /// </summary>
    public static Dictionary<int, List<FogPiece>> ReadFog(string lua)
    {
        var fog = new Dictionary<int, List<FogPiece>>();
        foreach (var line in Block(lua, "MapFog").Split('\n'))
        {
            var zone = Regex.Match(line, @"^\s*\[(\d+)\]\s*=\s*\{");
            if (!zone.Success) continue;
            fog[int.Parse(zone.Groups[1].Value)] = Regex.Matches(line,
                    @"\[""(\d+:\d+:\d+:\d+)""\]\s*=\s*\{\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*\}")
                .Select(m => new FogPiece(m.Groups[1].Value, int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value),
                    int.Parse(m.Groups[4].Value), int.Parse(m.Groups[5].Value), int.Parse(m.Groups[6].Value)))
                .ToList();
        }
        return fog;
    }

    /// <summary>The minimap's tiles: ns.MapMinimap's [world map][x * 64 + y] = file ID.</summary>
    public static Dictionary<int, Dictionary<int, int>> ReadMinimap(string lua)
    {
        var minimap = new Dictionary<int, Dictionary<int, int>>();
        Dictionary<int, int>? world = null;
        foreach (var line in Block(lua, "MapMinimap").Split('\n'))
        {
            if (Regex.Match(line, @"^\s*\[(\d+)\]\s*=\s*\{\s*$") is { Success: true } start)
            {
                minimap[int.Parse(start.Groups[1].Value)] = world = new();
                continue;
            }
            if (world == null) continue;
            foreach (Match m in Regex.Matches(line, @"\[(\d+)\]\s*=\s*(\d+)"))
                world[int.Parse(m.Groups[1].Value)] = int.Parse(m.Groups[2].Value);
        }
        return minimap;
    }

    /// <summary>
    /// The addon's list of the pieces of each zone's map you've explored: tips "<map> w.h.x.y ..." in base 36, a zone
    /// perhaps over several. By zone, the places (x, y) of its explored pieces on its art. Null until every tip is in.
    /// </summary>
    public static Dictionary<int, HashSet<(int X, int Y)>>? ReadExplored(IEnumerable<string?> tips)
    {
        var read = new Dictionary<int, HashSet<(int X, int Y)>>();
        foreach (var text in tips)
        {
            if (text == null) return null;
            var parts = text.Split(' ');
            if (!int.TryParse(parts[0], out int zone)) continue;
            var pieces = read.TryGetValue(zone, out var had) ? had : read[zone] = [];
            foreach (var piece in parts.Skip(1))
                if (piece.Split('.') is [_, _, var x, var y] && Base36(x) is int px && Base36(y) is int py) pieces.Add((px, py));
        }
        return read;
    }

    static int? Base36(string text)
    {
        int value = 0;
        foreach (char c in text)
        {
            int digit = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'z' ? c - 'a' + 10 : -1;
            if (digit < 0 || value > 100000) return null;
            value = value * 36 + digit;
        }
        return text.Length > 0 ? value : null;
    }

    /// <summary>A minimap tile's side in yards: the game's map is 64 tiles each way round the middle.</summary>
    public const double TileYards = 1600.0 / 3;

    /// <summary>Where a minimap tile lies on a continent's map (0 to 1): its north-west corner is (32 - y, 32 - x) tiles of world X and Y.</summary>
    public static Rect MinimapTileOn(Assignment world, int x, int y)
    {
        var (u0, v0) = world.ToMap((32 - y) * TileYards, (32 - x) * TileYards);
        var (u1, v1) = world.ToMap((31 - y) * TileYards, (31 - x) * TileYards);
        return new Rect(new Point(u0, v0), new Point(u1, v1));
    }

    // The part of a data file from "ns.<name> = {" to the closing brace at a line's start.
    static string Block(string lua, string name) =>
        Regex.Match(lua, @"ns\." + name + @"\s*=\s*\{(.*?)\n\}", RegexOptions.Singleline) is { Success: true } m ? m.Groups[1].Value : "";

    static SavedLayout? ReadSaved(string copy)
    {
        try
        {
            var path = Path.Combine(copy, "layout.json");
            return System.IO.File.Exists(path) ? JsonSerializer.Deserialize<SavedLayout>(System.IO.File.ReadAllText(path)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Copies the tiles into a new folder, makes the smaller levels from them, then puts it in place of the old copy.
    static SavedLayout? Copy(string addOns, Layout layout, Dictionary<string, string> data, string copy, string source)
    {
        string tiles = Path.Combine(addOns, TileFolder), bannerFolder = Path.Combine(addOns, BannerFolder);
        string cityMaskFolder = Path.Combine(addOns, CityMaskFolder), fogFolder = Path.Combine(addOns, FogFolder);
        var banners = ReadBanners(data[BannerFile]);
        string fresh = copy + ".new";
        if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
        Directory.CreateDirectory(fresh);
        int step = layout.Step;
        var names = new List<string>();
        var have = new List<(int I, int J)>();
        foreach (int key in layout.Keys)
        {
            int i = key / 256, j = key % 256;
            string from = Path.Combine(tiles, $"{i}_{j}.blp");
            if (!System.IO.File.Exists(from)) continue;
            System.IO.File.Copy(from, Path.Combine(fresh, Name(0, i, j)));
            names.Add(Name(0, i, j));
            have.Add((i, j));
        }
        if (have.Count == 0)
        {
            Directory.Delete(fresh, true);
            return null;
        }

        // The smaller levels: each tile four of the level before, halved. The level before is kept in memory (level 1
        // is about 70 tiles); level 0 is read back from the copies, four at a time.
        Func<(int I, int J), byte[]> load = t => Read(Path.Combine(fresh, Name(0, t.I, t.J))).Bgra;
        for (int level = 1; level < Levels; level++)
        {
            var made = new Dictionary<(int I, int J), byte[]>();
            foreach (var group in have.GroupBy(t => (I: t.I >> 1, J: t.J >> 1)))
            {
                var four = new byte[4 * step * step * 4];
                foreach (var t in group)
                    Pixels.Draw(four, 2 * step, 2 * step, load(t), step, step, (t.I & 1) * step, (t.J & 1) * step, blend: false);
                var half = Halve(four, 2 * step, 2 * step);
                GameData.SavePng(Path.Combine(fresh, Name(level, group.Key.I, group.Key.J)), half, step, step);
                names.Add(Name(level, group.Key.I, group.Key.J));
                made[group.Key] = half;
            }
            have = made.Keys.ToList();
            load = t => made[t];
        }

        // The banners whose pictures are there
        var copied = new List<Banner>();
        foreach (var banner in banners)
        {
            string from = Path.Combine(bannerFolder, $"{banner.City}.tga");
            if (!System.IO.File.Exists(from)) continue;
            System.IO.File.Copy(from, Path.Combine(fresh, $"banner_{banner.City}.tga"));
            copied.Add(banner);
        }

        // The cities' outlines: files named by the city's map ID
        var masks = new List<int>();
        if (Directory.Exists(cityMaskFolder))
            foreach (var file in Directory.GetFiles(cityMaskFolder, "*.tga"))
                if (int.TryParse(Path.GetFileNameWithoutExtension(file), out int city))
                {
                    System.IO.File.Copy(file, Path.Combine(fresh, $"citymask_{city}.tga"));
                    masks.Add(city);
                }

        // The fog pieces whose pictures are there: MapFog\<zone>_<n>.blp
        var fog = new Dictionary<int, List<FogPiece>>();
        foreach (var (zone, pieces) in ReadFog(data[FogFile]))
        {
            var kept = pieces.Where(p => System.IO.File.Exists(Path.Combine(fogFolder, $"{zone}_{p.N}.blp"))).ToList();
            foreach (var piece in kept)
                System.IO.File.Copy(Path.Combine(fogFolder, $"{zone}_{piece.N}.blp"), Path.Combine(fresh, $"fog_{zone}_{piece.N}.blp"));
            if (kept.Count > 0) fog[zone] = kept;
        }

        // The ground's textures and data, as they are
        string textures = Path.Combine(addOns, TextureRoot);
        Directory.CreateDirectory(Path.Combine(fresh, "tex"));
        foreach (var name in GroundFolders)
        {
            string from = Path.Combine(textures, name);
            if (!Directory.Exists(from)) continue;
            Directory.CreateDirectory(Path.Combine(fresh, "tex", name));
            foreach (var file in Directory.GetFiles(from))
                System.IO.File.Copy(file, Path.Combine(fresh, "tex", name, Path.GetFileName(file)));
        }
        foreach (var name in GroundFiles)
            if (System.IO.File.Exists(Path.Combine(textures, name)))
                System.IO.File.Copy(Path.Combine(textures, name), Path.Combine(fresh, "tex", name));
        // the caves' maps' tiles: OpenMap's own copies of the game's, which it draws in their place (Tiles.lua)
        Directory.CreateDirectory(Path.Combine(fresh, "tex", "MapTile"));
        foreach (var cave in LuaData.Read(data[CavesFile], "ns.MapCaves")?.Keys.Values.OfType<LuaTable>() ?? [])
            foreach (double id in cave.Table(11).Nums())
            {
                string from = Path.Combine(textures, "MapTile", $"{id}.blp"), to = Path.Combine(fresh, "tex", "MapTile", $"{id}.blp");
                if (System.IO.File.Exists(from) && !System.IO.File.Exists(to)) System.IO.File.Copy(from, to);
            }
        Directory.CreateDirectory(Path.Combine(fresh, "data"));
        foreach (var file in GroundData)
            System.IO.File.WriteAllText(Path.Combine(fresh, "data", Path.GetFileName(file)), data[file]);

        var saved = new SavedLayout(source, layout.Px, step, names, copied, masks, ReadLevels(data[LevelFile]),
            ReadFishing(data[FishingFile]), fog, ReadMinimap(data[MinimapFile]));
        System.IO.File.WriteAllText(Path.Combine(fresh, "layout.json"), JsonSerializer.Serialize(saved));
        if (Directory.Exists(copy)) Directory.Delete(copy, true);
        Directory.Move(fresh, copy);
        return saved;
    }

    /// <summary>A tile's pixels, BGRA: its own px only (a copied tile's edge px, its neighbours', cut off).</summary>
    public static (byte[] Bgra, int W, int H) Read(string path)
    {
        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            var source = new FormatConvertedBitmap(Load(path), PixelFormats.Bgra32, null, 0);
            var bgra = new byte[source.PixelWidth * source.PixelHeight * 4];
            source.CopyPixels(bgra, source.PixelWidth * 4, 0);
            return (bgra, source.PixelWidth, source.PixelHeight);
        }
        using var stream = System.IO.File.OpenRead(path);
        var pixels = new BLPFile(stream).GetPixels(0, out int w, out int h);
        int ow = w - 2, oh = h - 2;
        var own = new byte[ow * oh * 4];
        for (int y = 0; y < oh; y++) Buffer.BlockCopy(pixels, ((y + 1) * w + 1) * 4, own, y * ow * 4, ow * 4);
        return (own, ow, oh);
    }

    /// <summary>
    /// How far the tiles' colour is taken out (0 to 1): OpenMap's "Take colour out" setting, past what they were baked
    /// at (none).
    /// </summary>
    public double Desaturation { get; set; }

    /// <summary>A tile to draw, frozen so it can be handed from the thread that read it.</summary>
    public BitmapSource Picture(int level, int i, int j)
    {
        string path = File(level, i, j) ?? throw new FileNotFoundException("No tile there", Name(level, i, j));
        double desat = Desaturation;
        if (level > 0 && desat <= 0) return Load(path);
        var (bgra, w, h) = Read(path);
        // WoW's SetDesaturation: each pixel moved that far toward its grey
        for (int p = 0; desat > 0 && p < bgra.Length; p += 4)
        {
            double grey = 0.299 * bgra[p + 2] + 0.587 * bgra[p + 1] + 0.114 * bgra[p];
            for (int c = 0; c < 3; c++) bgra[p + c] = (byte)Math.Round(bgra[p + c] + (grey - bgra[p + c]) * desat);
        }
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
        image.Freeze();
        return image;
    }

    static BitmapImage Load(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad; // read it all now, so the file isn't held open
        image.UriSource = new Uri(path, UriKind.Absolute);
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>
    /// Half the size, each pixel the four under it. Mixed by their alpha, so the clear pixels around the land (black
    /// in the file) don't darken its edge.
    /// </summary>
    public static byte[] Halve(byte[] bgra, int w, int h)
    {
        int hw = w / 2, hh = h / 2;
        var half = new byte[hw * hh * 4];
        for (int y = 0; y < hh; y++)
            for (int x = 0; x < hw; x++)
            {
                int a = 0, b = 0, g = 0, r = 0;
                for (int dy = 0; dy < 2; dy++)
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int p = ((2 * y + dy) * w + 2 * x + dx) * 4, alpha = bgra[p + 3];
                        a += alpha;
                        b += bgra[p] * alpha;
                        g += bgra[p + 1] * alpha;
                        r += bgra[p + 2] * alpha;
                    }
                int q = (y * hw + x) * 4;
                if (a == 0) continue;
                half[q] = (byte)(b / a);
                half[q + 1] = (byte)(g / a);
                half[q + 2] = (byte)(r / a);
                half[q + 3] = (byte)((a + 2) / 4);
            }
        return half;
    }

    /// <summary>
    /// The level to draw at and the tiles in view. <paramref name="view"/> is the part of Azeroth's map on screen (0
    /// to 1), <paramref name="screenWidth"/> its width in screen px; the world map's art is
    /// <paramref name="worldWidth"/> by <paramref name="worldHeight"/> units. The level is the smallest whose px are
    /// still at least the screen's: drawn at most twice too big, never blown up.
    /// </summary>
    public (int Level, List<(int I, int J)> Tiles) InView(Rect view, double screenWidth, double worldWidth, double worldHeight)
    {
        double across = worldWidth * Px, down = worldHeight * Px; // the world in finest px
        double scale = screenWidth / (view.Width * across);       // screen px per finest px
        int level = Math.Clamp((int)Math.Floor(Math.Log2(1 / scale)), 0, Levels - 1);
        double tile = (double)Step * (1 << level);
        int i0 = Math.Max(0, (int)Math.Floor(view.Left * across / tile)), i1 = (int)Math.Floor(view.Right * across / tile);
        int j0 = Math.Max(0, (int)Math.Floor(view.Top * down / tile)), j1 = (int)Math.Floor(view.Bottom * down / tile);
        var tiles = new List<(int, int)>();
        for (int i = i0; i <= Math.Min(i1, 255); i++)
            for (int j = j0; j <= Math.Min(j1, 255); j++)
                if (File(level, i, j) != null) tiles.Add((i, j));
        return (level, tiles);
    }

    /// <summary>Where a tile lies on Azeroth's map (0 to 1).</summary>
    public Rect Box(int level, int i, int j, double worldWidth, double worldHeight)
    {
        double tile = (double)Step * (1 << level), across = worldWidth * Px, down = worldHeight * Px;
        return new Rect(i * tile / across, j * tile / down, tile / across, tile / down);
    }
}

/// <summary>The copy's own record: what it was copied from, how its tiles lie, and its files.</summary>
public sealed record SavedLayout(string Source, double Px, int Step, List<string> Files, List<OpenMapArt.Banner>? Banners = null,
    List<int>? CityMasks = null, Dictionary<int, int[]>? Levels = null, Dictionary<int, int>? Fishing = null,
    Dictionary<int, List<FogPiece>>? Fog = null, Dictionary<int, Dictionary<int, int>>? Minimap = null);

/// <summary>
/// A piece of a zone's map that exploring shows (Key: its "w:h:x:y" on the zone's art), and its fog picture: number N
/// of the zone's, of which the top left UsedW by UsedH px of FileW by FileH cover the piece.
/// </summary>
public sealed record FogPiece(string Key, int N, int UsedW, int UsedH, int FileW, int FileH);
