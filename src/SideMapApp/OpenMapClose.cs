using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace SideMapApp;

/// <summary>
/// The minimap's detail over the painted map, as OpenMap draws it (Map\Close.lua, MIT): the game's minimap tiles,
/// softened and warmed toward the parchment with a hint of the zone's own colour, drawn through each continent's land
/// so the minimap's sea is left out. From further out than its own tiles can be drawn, OpenMap's smaller copies of it;
/// in the gaps between zones (under the zones' art), the tiles there from further out still. How strong, and from
/// what zoom, comes from your OpenMap settings. Underground, the caves and dungeon entrances surfacing as you zoom
/// onto one, and inside Ironforge and the Undercity the game's minimap of the city. Translated from OpenMap's Lua: the
/// numbers are its own. Placed in world units (Azeroth's art px).
/// </summary>
public sealed class OpenMapClose
{
    static readonly (double From, double To) MiniFade = (20, 34), DeepFade = (30, 48), GapFade = (4, 8);
    // tiles in view where the game's own take over from the copies, and tiles across where the finer copy takes over
    static readonly (double From, double To) NativeFrom = (64, 36), FineFrom = (40, 24);
    const double MiniFromLeast = 1;   // minimapFrom's least: from the whole world
    const double CityMini = 0.5;      // the most the minimap shows over a city's own map
    const double GapMix = 0.6;
    const int GapMax = 220;           // tiles at most in the gaps (they start further out, so more are in view)
    // the minimap keeps its own colours, softened and warmed toward the map's parchment, with only a hint of the
    // zone's own colour, so it sits in the painted map's palette without being recoloured
    const double MiniDesat = 0.35, ToneShare = 0.25;
    static readonly (double R, double G, double B) Paper = (1, 0.93, 0.80), DefaultTone = (0.56, 0.45, 0.17);
    static readonly double[] GapReach = [0, 0.004, 0.009, 0.016]; // how far round a point in a gap to look for a zone
    const long Gap = 1L << 32; // (a gap's tile, tinted by the nearest zone, kept apart from the same tile over a zone)
    // a cave surfaces from 4 times its longer side across the view to 1.8, once the zoom is past 28 to 40 (a big one
    // would rise over its whole zone); the world above dims for the one the view's centred on
    static readonly (double From, double To) UnderRange = (1.8, 4), UnderZoom = (28, 40), FocusRange = (0.35, 0.8);
    static readonly HashSet<int> UnderNoWait = [33];  // (not waiting: a landmark you look at from further out, Blackrock Mountain's inside)
    static readonly HashSet<int> UnderSkip = [34, 35]; // (a mountain's deeper floors never surface by themselves: they lie under its main one)
    const double CaveMargin = 0.25;  // the zoom goes on over a cave this much of its size past each side
    const double DimMost = 0.45, GrainBox = 1.8;
    static readonly Color DimColor = Color.FromRgb(13, 9, 5); // (0.05, 0.035, 0.02)

    /// <summary>A continent: its map, the game's world map its minimap is of (0, 1), its box in world units, its yards.</summary>
    public sealed record Continent(int Id, int World, Rect Box, Assignment Yards);

    // A picture of the game's minimap inside a place: its file (a file ID, or OpenMap's mended copy), its middle (yards),
    // the side of the square round it (yards), its turn (radians), its texture coordinates' right and top
    sealed record Picture(object File, double X, double Y, double Side, double Turn, double U1, double V0);

    // A cave: Blizzard's map of it (keyed by its map ID: its art's tiles) or the game's minimap of it (keyed by minus its
    // place in OpenMap's list: its pictures), its world map (0, 1), its box in world units, whether it surfaces (one floor
    // a place), whether the zoom goes on over it
    sealed record Cave(int Key, int World, Rect Box, bool Surfaces, bool Deeper, double[]? Tiles, Picture[]? Pictures);

    // The game's minimap of a place inside (a cave, an underground city): its pictures lowest floor first, under the ones
    // above it, softened and toned, each drawn once it's in from the game's files
    sealed class Inside(Picture[] pictures, int world, (double R, double G, double B) tone)
    {
        public readonly Picture[] Pictures = pictures;
        public readonly int World = world;
        public readonly (double R, double G, double B) Tone = tone;
        public readonly Canvas Canvas = new() { Visibility = Visibility.Collapsed };
        public readonly Image?[] Drawn = new Image?[pictures.Length];
        public int Left = pictures.Length;
    }

    // One continent's pictures in one layer, through one mask over the continent's box, at one strength. They don't
    // overlap, so the one mask over them all is each one's, as in the game.
    sealed class Group
    {
        public readonly Canvas Canvas;
        public readonly Rect Box;
        public readonly Dictionary<long, Image> Shown = new();

        public Group(Rect box, BitmapSource? mask, Panel on)
        {
            Box = box;
            Canvas = new Canvas { Width = box.Width, Height = box.Height, Visibility = Visibility.Collapsed };
            if (mask != null)
            {
                var brush = new ImageBrush(mask) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(box.Size) };
                brush.Freeze();
                Canvas.OpacityMask = brush;
            }
            Canvas.SetLeft(Canvas, box.X);
            Canvas.SetTop(Canvas, box.Y);
            on.Children.Add(Canvas);
        }

        // a picture over `at` (world units)
        public void Add(long key, BitmapSource picture, Rect at)
        {
            var image = new Image { Source = picture, Stretch = Stretch.Fill, Width = at.Width, Height = at.Height };
            Canvas.SetLeft(image, at.X - Box.X);
            Canvas.SetTop(image, at.Y - Box.Y);
            Canvas.Children.Add(image);
            Shown[key] = image;
        }

        // the pictures wanted kept, the rest let go, all at `alpha`
        public void Keep(HashSet<long> wanted, double alpha)
        {
            foreach (var (key, image) in Shown.Where(s => !wanted.Contains(s.Key)).ToList())
            {
                Canvas.Children.Remove(image);
                Shown.Remove(key);
            }
            Canvas.Opacity = alpha;
            Canvas.Visibility = alpha > 0.003 && Shown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    readonly OpenMapArt art;
    readonly OpenMapSettings settings;
    readonly double W, H;
    readonly IReadOnlyList<Continent> continents;
    readonly Func<int, Raster?> tilePixels;           // a game file's pixels by file ID; null while it loads
    readonly Func<double, double, int?> zoneAt;       // the deepest zone (or city) at a point on the world (0 to 1)
    readonly Dictionary<int, (double R, double G, double B)> tones = new();
    readonly Dictionary<int, List<(int Per, HashSet<int> Keys)>> lods = new();   // by world map, finest first
    readonly Dictionary<int, HashSet<int>> gapSets = new();                       // by continent: the tiles touching a gap
    // by continent: the copies (finest first), the game's own tiles, the tiles in the gaps
    readonly Dictionary<int, (Group[] Lods, Group Native, Group Gaps)> groups = new();
    readonly Dictionary<string, BitmapSource?> lodPictures = new();
    readonly Lru<long, BitmapSource> made = new(64); // tiles' pictures as tinted, the 64 used last (a megabyte each),
                                                     // for when they come back in view
    readonly Canvas layer, caveLayer;
    readonly Func<int, (Rect Box, double Shown)?> undergroundCity;
    readonly List<Cave> caves = new();
    readonly Dictionary<int, UIElement> caveFrames = new();   // by key, made the first time each surfaces
    readonly Dictionary<int, Inside> insides = new();          // the minimap's caves, by key
    readonly Dictionary<int, (int World, Picture[] Pictures)> cityMinimap = new();
    readonly Dictionary<int, Inside> cityPictures = new();
    readonly Rectangle dim = new() { Fill = Frozen(new SolidColorBrush(DimColor)), Visibility = Visibility.Collapsed };
    readonly List<(Rectangle Rect, int Octave, bool Tooth)> grains = new();

    /// <summary>
    /// The minimap on <paramref name="layer"/> (in world units, over the zones' art), and in the gaps on
    /// <paramref name="gapLayer"/> (the ground's, under it), for a world of <paramref name="worldW"/> by
    /// <paramref name="worldH"/> units; the caves on <paramref name="caveLayer"/> (over the minimap).
    /// <paramref name="undergroundCity"/>: Ironforge's or the Undercity's box (world units) and how far its own map has
    /// come in, null while it isn't drawn.
    /// </summary>
    public OpenMapClose(OpenMapArt art, OpenMapSettings settings, double worldW, double worldH, IReadOnlyList<Continent> continents,
        Func<int, Raster?> tilePixels, Func<double, double, int?> zoneAt, Canvas layer, Canvas gapLayer, Canvas caveLayer,
        Func<int, (Rect Box, double Shown)?> undergroundCity)
    {
        (this.art, this.settings, W, H, this.continents, this.tilePixels, this.zoneAt, this.layer, this.caveLayer, this.undergroundCity) =
            (art, settings, worldW, worldH, continents, tilePixels, zoneAt, layer, caveLayer, undergroundCity);
        if (LuaData.Read(art.Data("Tones.lua"), "ns.MapTones") is { } t)
            foreach (var (key, value) in t.Keys)
                if (key is double id && value is LuaTable rgb && rgb.Nums() is [var r, var g, var b]) tones[(int)id] = (r, g, b);
        if (LuaData.Read(art.Data("MinimapLOD.lua"), "ns.MapMinimapLOD") is { } l)
            foreach (var (key, value) in l.Keys)
                if (key is double world && value is LuaTable levels)
                    lods[(int)world] = levels.List.OfType<LuaTable>()
                        .Select(lv => ((int)lv.Num(1), lv.Table(2).Nums().Select(n => (int)n).ToHashSet())).ToList();
        if (LuaData.Read(art.Data("Gaps.lua"), "ns.MapGaps")?["minimap"] is LuaTable gapData)
            foreach (var (key, value) in gapData.Keys)
                if (key is double id && value is LuaTable list) gapSets[(int)id] = list.Nums().Select(n => (int)n).ToHashSet();

        // drawn coarse under fine under the game's own tiles, each continent through its land; the gaps' through theirs
        int most = lods.Values.Select(x => x.Count).DefaultIfEmpty(0).Max();
        var land = continents.ToDictionary(c => c.Id, c => Tex(@"MapMiniLand\" + c.Id));
        var lodGroups = continents.ToDictionary(c => c.Id, _ => new Group[most]);
        for (int level = most - 1; level >= 0; level--)
            foreach (var c in continents)
                lodGroups[c.Id][level] = new Group(c.Box, land[c.Id], layer);
        foreach (var c in continents)
            groups[c.Id] = (lodGroups[c.Id], new Group(c.Box, land[c.Id], layer), new Group(c.Box, Tex(@"MapGapMask\" + c.Id), gapLayer));

        // the caves: Blizzard's (one floor a place: a cave or dungeon entrance with several in one spot, Tiragarde Keep,
        // shows its first), then the minimap's; the underground cities' minimap
        if (LuaData.Read(art.Data("Caves.lua"), "ns.MapCaves") is { } blizzard)
        {
            var first = new Dictionary<string, int>();
            foreach (var (key, value) in blizzard.Keys)
                if (key is double id && value is LuaTable c && !UnderSkip.Contains((int)id) && c[1] is string name
                    && (!first.TryGetValue(name, out int f) || id < f))
                    first[name] = (int)id;
            foreach (var (key, value) in blizzard.Keys)
                if (key is double id && value is LuaTable c && CaveBox((int)c.Num(2), c.Num(3), c.Num(4), c.Num(5), c.Num(6)) is { } box)
                    caves.Add(new Cave((int)id, (int)c.Num(2), box, c[1] is string name && first.GetValueOrDefault(name) == (int)id,
                        !UnderSkip.Contains((int)id), c.Table(11).Nums(), null));
        }
        string inside = art.Data("CaveMinimap.lua");
        var known = new Dictionary<string, object?> { ["ns.Media.tex"] = "" }; // (OpenMap's textures: by their path in its copy)
        if (LuaData.Read(inside, "ns.MapCaveMinimap", known) is { } mini)
            for (int i = 0; i < mini.List.Count; i++)
                if (mini.List[i] is LuaTable c && CaveBox((int)c.Num(1), c.Num(2), c.Num(3), c.Num(4), c.Num(5)) is { } box)
                    caves.Add(new Cave(-(i + 1), (int)c.Num(1), box, true, true, null, Pictures(c.Table(6))));
        if (LuaData.Read(inside, "ns.MapCityMinimap", known) is { } cities)
            foreach (var (key, value) in cities.Keys)
                if (key is double id && value is LuaTable c && OnWorld((int)c.Num(1), 0, 0) != null)
                    cityMinimap[(int)id] = ((int)c.Num(1), Pictures(c.Table(6)));

        // over the world above a cave: heavier grain, then the dim, then the caves
        foreach (var (name, tooth) in new[] { ("MapGrain", false), ("MapTooth", true) })
            if (Tex(name) is { } picture)
                for (int octave = 1; octave <= 2; octave++)
                {
                    var rect = OpenMapGround.Pattern(picture, new Rect(0, 0, 1, 1));
                    rect.Visibility = Visibility.Collapsed;
                    caveLayer.Children.Add(rect);
                    grains.Add((rect, octave, tooth));
                }
        caveLayer.Children.Add(dim);
    }

    /// <summary>
    /// Shows the minimap for a view (<paramref name="view"/>: the part of the world on screen, 0 to 1) at OpenMap's
    /// zoom <paramref name="steps"/> (1: the whole world in view). <paramref name="underground"/>: how much the view's
    /// middle is in an underground city's own map (Ironforge, the Undercity: the minimap there is the surface over
    /// it); <paramref name="surface"/>: in another city's (no more than half shows there). <paramref name="world"/>: the
    /// game's world map (0, 1) of the continent the view's middle is on (its caves surface). Gives how far the cave the
    /// view's centred on has surfaced, 0 to 1: the world above it goes out of focus.
    /// </summary>
    public double SetView(Rect view, double steps, double underground, double surface, int? world)
    {
        var s = settings;
        double baseMix = s.Minimap ? s.MinimapMix : 0;
        double k = s.MinimapFrom / MiniFade.From; // (sooner or later: the fades move with it; the take-over only later)
        var miniFade = (MiniFade.From * k, MiniFade.To * k);
        var deepFade = (DeepFade.From * Math.Max(1, k), DeepFade.To * Math.Max(1, k));
        double most = s.MinimapDeep;
        double mix = Math.Min(baseMix, most) * (s.MinimapFrom <= MiniFromLeast ? 1 : Smooth(steps, miniFade));
        if (baseMix > 0) mix += (most - mix) * Smooth(steps, deepFade);
        double inside = mix; // (inside the underground cities: their own minimap)
        mix *= 1 - underground;
        double cityMost = s.CityMinimap ? CityMini : 0;
        if (mix > cityMost) mix += (cityMost - mix) * surface;
        double gapAlpha = s.Minimap && s.GapMinimap ? GapMix * Smooth(steps, GapFade) : 0;

        var seen = new Rect(view.X * W, view.Y * H, view.Width * W, view.Height * H);
        int gapTiles = 0;
        foreach (var c in continents)
        {
            var (lodGroups, native, gaps) = groups[c.Id];
            var wantedLod = lodGroups.Select(_ => new HashSet<long>()).ToArray();
            var wanted = new HashSet<long>();
            var wantedGap = new HashSet<long>();
            var alphas = new double[lodGroups.Length];
            double a3 = 0;
            bool inView = c.Box.IntersectsWith(seen) && art.Minimap.ContainsKey(c.World);
            if (inView && mix > 0.01) (a3, alphas) = ShowMinimap(c, seen, mix, wanted, wantedLod);
            if (inView && gapAlpha > 0.01 && gapSets.TryGetValue(c.Id, out var set)) ShowGaps(c, set, seen, wantedGap, ref gapTiles);
            for (int level = 0; level < lodGroups.Length; level++) lodGroups[level].Keep(wantedLod[level], alphas[level]);
            native.Keep(wanted, a3);
            gaps.Keep(wantedGap, gapAlpha);
        }
        ShowCities(seen, inside);
        return ShowUnderground(seen, steps, world);
    }

    // The underground cities (Ironforge, the Undercity): the minimap over them is the surface's, kept off them. Inside,
    // the game's minimap draws the city's own building: its pictures go over the city's own map and fade in with it, as
    // the minimap goes over a city in the open: at the minimap's mix, no more than half (none with cityMinimap off). Not
    // a cave: nothing dims round it.
    void ShowCities(Rect seen, double mix)
    {
        double most = settings.CityMinimap ? CityMini : 0;
        foreach (var (id, (world, pictures)) in cityMinimap)
        {
            var city = undergroundCity(id);
            bool near = city is { } c && c.Box.IntersectsWith(seen) && c.Shown > 0.01;
            if (!cityPictures.TryGetValue(id, out var inside))
            {
                if (!near || mix <= 0.004) continue;
                cityPictures[id] = inside = new Inside(pictures, world, TileTone(city!.Value.Box)); // (the minimap's own tint there)
                layer.Children.Insert(0, inside.Canvas); // (on the city's own map: under the minimap)
            }
            double a = near ? Math.Round(Math.Min(mix, most) * 50) / 50 : 0;
            if (a > 0) Fill(inside);
            inside.Canvas.Opacity = a * (city?.Shown ?? 0);
            inside.Canvas.Visibility = inside.Canvas.Opacity > 0.003 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // Every cave in view on the continent surfaces by how much of the view it fills, once the zoom is deep enough, and
    // stays while it's on screen. The world above dims, and goes out of focus under heavier grain, for the one the view's
    // centred on only, so panning about doesn't darken the whole map. Gives how far that one has surfaced. (OpenMap also
    // keeps one under land still unexplored down while that's hidden: the app doesn't hide it.)
    double ShowUnderground(Rect seen, double steps, int? world)
    {
        var surfacing = new Dictionary<int, double>();
        double focus = 0;
        var mid = Mid(seen);
        if (settings.Underground && world != null)
            foreach (var c in caves.Where(c => c.Surfaces && c.World == world && c.Box.IntersectsWith(seen)))
            {
                double fill = Math.Min(seen.Width / c.Box.Width, seen.Height / c.Box.Height); // view / cave, its longer way
                double t = (1 - Smooth(fill, UnderRange)) * (UnderNoWait.Contains(c.Key) ? 1 : Smooth(steps, UnderZoom));
                if (t <= 0.01) continue;
                surfacing[c.Key] = t;
                var at = Mid(c.Box);
                double off = Math.Max(Math.Abs(at.X - mid.X) / (seen.Width / 2), Math.Abs(at.Y - mid.Y) / (seen.Height / 2));
                focus = Math.Max(focus, t * (1 - Smooth(off, FocusRange)));
            }
        foreach (var (key, frame) in caveFrames)
            if (!surfacing.ContainsKey(key)) frame.Visibility = Visibility.Collapsed;
        foreach (var c in caves.Where(c => surfacing.ContainsKey(c.Key)))
        {
            var frame = CaveFrame(c);
            frame.Opacity = surfacing[c.Key];
            frame.Visibility = Visibility.Visible;
        }
        // the dim, a little past the view
        dim.Visibility = focus > 0.01 ? Visibility.Visible : Visibility.Collapsed;
        if (focus > 0.01)
        {
            dim.Width = seen.Width * 3;
            dim.Height = seen.Height * 3;
            Canvas.SetLeft(dim, mid.X - seen.Width * 1.5);
            Canvas.SetTop(dim, mid.Y - seen.Height * 1.5);
            dim.Opacity = DimMost * focus;
        }
        Grain(seen, Math.Min(1.4, focus * 1.4));
        return focus;
    }

    // A cave's map, made the first time it surfaces; the minimap's filled in as its pictures come in
    UIElement CaveFrame(Cave c)
    {
        if (!caveFrames.TryGetValue(c.Key, out var frame))
        {
            if (c.Pictures is { } pictures)
            {
                var inside = insides[c.Key] = new Inside(pictures, c.World, Paper); // (toned as the minimap is up close)
                frame = inside.Canvas;
                caveLayer.Children.Add(frame);
            }
            else frame = BlizzardCave(c);
            caveFrames[c.Key] = frame;
        }
        if (insides.TryGetValue(c.Key, out var m)) Fill(m);
        return frame;
    }

    // Blizzard's own map of a cave (a micro map): its art, 4 by 3 tiles of 256 px of which 1002 by 668 show, over the
    // cave's box, frameless through its mask
    UIElement BlizzardCave(Cave c)
    {
        const int w = 1002, h = 668;
        var px = new byte[w * h * 4];
        for (int n = 0; n < c.Tiles!.Length; n++)
        {
            string name = $@"MapTile\{c.Tiles[n]}.blp";
            if (art.TexturePath(name) == null) continue;
            var (bgra, tw, th) = art.Texture(name);
            int x0 = n % 4 * 256, y0 = n / 4 * 256, pw = Math.Min(Math.Min(tw, 256), w - x0), ph = Math.Min(Math.Min(th, 256), h - y0);
            for (int y = 0; y < ph; y++) Buffer.BlockCopy(bgra, y * tw * 4, px, ((y0 + y) * w + x0) * 4, pw * 4);
        }
        var frame = new Canvas { Width = c.Box.Width, Height = c.Box.Height };
        if (Tex(@"MapCave\" + c.Key) is { } mask)
            frame.OpacityMask = Frozen(new ImageBrush(mask) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(c.Box.Size) });
        frame.Children.Add(new Image { Source = new Raster(px, w, h).Bitmap(), Stretch = Stretch.Fill, Width = c.Box.Width, Height = c.Box.Height });
        Canvas.SetLeft(frame, c.Box.X);
        Canvas.SetTop(frame, c.Box.Y);
        caveLayer.Children.Add(frame);
        return frame;
    }

    // The pictures of a place inside not drawn yet that have come in, each in its place among the floors
    void Fill(Inside m)
    {
        for (int i = 0, drawn = 0; i < m.Pictures.Length && m.Left > 0; i++)
        {
            if (m.Drawn[i] != null)
            {
                drawn++;
                continue;
            }
            var p = m.Pictures[i];
            var pixels = p.File is string mended ? (art.TexturePath(mended + ".tga") != null ? Raster.Of(art.Texture(mended + ".tga")) : null)
                : tilePixels((int)(double)p.File);
            if (pixels is not { } got) continue;
            var image = MiniImage(p, m.World, OpenMapGround.Recolored(got, MiniDesat, m.Tone.R, m.Tone.G, m.Tone.B).Bitmap());
            m.Canvas.Children.Insert(drawn++, image);
            m.Drawn[i] = image;
            m.Left--;
        }
    }

    // A picture of the minimap inside: the square round it, its side on its middle, with the picture where its texture
    // coordinates lay it (0 to u1 across, v0 to 1 down: past the picture, nothing), all turned about the middle,
    // counter-clockwise as WoW's SetRotation turns a texture
    Image MiniImage(Picture p, int world, BitmapSource picture)
    {
        var mid = OnWorld(world, p.X, p.Y)!.Value;
        var (ku, kv) = PerYard(world);
        double w = p.Side * ku, h = p.Side * kv, top = -p.V0 / (1 - p.V0) * h;
        var image = new Image
        {
            Source = picture, Stretch = Stretch.Fill, Width = w / p.U1, Height = h - top,
            RenderTransform = new RotateTransform(-p.Turn * 180 / Math.PI, w / 2, h / 2 - top),
        };
        Canvas.SetLeft(image, mid.X - w / 2);
        Canvas.SetTop(image, mid.Y - h / 2 + top);
        return image;
    }

    // The world above a cave out of focus: heavier grain (UpdateGrain), the parchment's grain and its tooth each at two
    // sizes, crossfading as the view halves, so a mottle stays about a third of the view; laid a little past it
    void Grain(Rect seen, double amount)
    {
        double want = Math.Log2(seen.Width * 0.35), n = Math.Floor(want), f = want - n;
        var mid = Mid(seen);
        var box = new Rect(mid.X - seen.Width / 2 * GrainBox, mid.Y - seen.Height / 2 * GrainBox, seen.Width * GrainBox, seen.Height * GrainBox);
        foreach (var (rect, octave, tooth) in grains)
        {
            double a = amount <= 0.01 ? 0 : Math.Min(1, (octave == 1 ? 1 - f : f) * amount * (tooth ? 0.9 : 0.7));
            rect.Visibility = a > 0.004 ? Visibility.Visible : Visibility.Collapsed;
            if (a <= 0.004) continue;
            double size = Math.Pow(2, n + octave - 1) / (tooth ? 6 : 1); // (world units a repeat, from the world's corner)
            rect.Width = box.Width;
            rect.Height = box.Height;
            Canvas.SetLeft(rect, box.X);
            Canvas.SetTop(rect, box.Y);
            OpenMapGround.Tile(rect, Math.Floor(box.X / size) * size, Math.Floor(box.Y / size) * size, size, size);
            rect.Opacity = a;
        }
    }

    /// <summary>
    /// The smallest cave round a point (world units), with a quarter of its size to spare each side, while caves are on:
    /// the zoom goes on in over one till its map fills the view. Null where there's none.
    /// </summary>
    public Rect? CaveAt(double x, double y)
    {
        if (!settings.Underground) return null;
        Rect? best = null;
        foreach (var c in caves.Where(c => c.Deeper))
        {
            var r = c.Box;
            double mx = r.Width * CaveMargin, my = r.Height * CaveMargin;
            if (x >= r.Left - mx && x <= r.Right + mx && y >= r.Top - my && y <= r.Bottom + my
                && (best == null || r.Width * r.Height < best.Value.Width * best.Value.Height))
                best = r;
        }
        return best;
    }

    // A point in yards on a game world map (0, 1) in world units, through its continent's map; null with none
    Point? OnWorld(int world, double x, double y)
    {
        if (continents.FirstOrDefault(c => c.World == world) is not { } c) return null;
        var (u, v) = c.Yards.ToMap(x, y);
        return new Point(c.Box.X + u * c.Box.Width, c.Box.Y + v * c.Box.Height);
    }

    // A box in yards (min X, Y to max X, Y) on a game world map in world units
    Rect? CaveBox(int world, double minX, double minY, double maxX, double maxY) =>
        OnWorld(world, maxX, maxY) is { } a && OnWorld(world, minX, minY) is { } b ? new Rect(a, b) : null;

    // world units a yard on a game world map: east-west, north-south
    (double U, double V) PerYard(int world)
    {
        var o = OnWorld(world, 0, 0)!.Value;
        return (Math.Abs(OnWorld(world, 0, 1000)!.Value.X - o.X) / 1000, Math.Abs(OnWorld(world, 1000, 0)!.Value.Y - o.Y) / 1000);
    }

    static Picture[] Pictures(LuaTable p) =>
        Enumerable.Range(0, p.List.Count / 7).Select(i => new Picture(p[i * 7 + 1]!, p.Num(i * 7 + 2), p.Num(i * 7 + 3),
            p.Num(i * 7 + 4), p.Num(i * 7 + 5), p.Num(i * 7 + 6), p.Num(i * 7 + 7))).ToArray();

    static Point Mid(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    static T Frozen<T>(T brush) where T : Freezable
    {
        brush.Freeze();
        return brush;
    }

    // The game's tiles (64 in view at most) over the copies, finer over coarser, their strengths set so the three add
    // up to the mix: the finer takes over as fewer tiles are in view. Gives the tiles' strength and each copy's.
    (double A3, double[] Lods) ShowMinimap(Continent c, Rect seen, double mix, HashSet<long> wanted, HashSet<long>[] wantedLod)
    {
        var files = art.Minimap[c.World];
        var (lodGroups, native, _) = groups[c.Id];
        var (x0, x1, y0, y1) = TileRange(c.Yards, OnContinent(c, seen));
        int count = (x1 - x0 + 1) * (y1 - y0 + 1), across = Math.Max(x1 - x0 + 1, y1 - y0 + 1);
        var levels = lods.GetValueOrDefault(c.World) ?? [];
        double wn = count <= 64 ? (levels.Count > 0 ? Smooth(count, NativeFrom) : 1) : 0;
        double fine = Smooth(across, FineFrom);
        double a3 = mix * wn;
        double a2 = a3 < 1 ? mix * (1 - wn) * fine / (1 - a3) : 0;
        double a1 = mix * (1 - wn) * (1 - fine) / Math.Max(1e-3, (1 - a2) * (1 - a3));
        var alphas = new double[lodGroups.Length];
        for (int level = 0; level < levels.Count && level < lodGroups.Length; level++)
        {
            double a = Math.Min(1, level == 0 ? a2 : a1);
            if (a <= 0.005) continue;
            alphas[level] = a;
            var (per, keys) = levels[level];
            for (int col = Div(x0, per); col <= Div(x1, per); col++)
                for (int row = Div(y0, per); row <= Div(y1, per); row++)
                {
                    if (!keys.Contains(col * 64 + row)) continue;
                    long key = col * 64 + row;
                    if (!lodGroups[level].Shown.ContainsKey(key))
                    {
                        string name = $@"MapMiniLOD\{c.World}_{per}_{col}_{row}.tga";
                        if (!lodPictures.TryGetValue(name, out var picture))
                            lodPictures[name] = picture = art.TexturePath(name) != null
                                ? OpenMapGround.Recolored(Raster.Of(art.Texture(name)), MiniDesat, 1, 1, 1).Bitmap() : null;
                        if (picture == null) continue;
                        lodGroups[level].Add(key, picture,
                            Rect.Union(TileBox(c, col * per, row * per), TileBox(c, (col + 1) * per - 1, (row + 1) * per - 1)));
                    }
                    wantedLod[level].Add(key);
                }
        }
        if (count > 64 || a3 <= 0.005) return (0, alphas);
        for (int x = Math.Max(0, x0); x <= Math.Min(63, x1); x++)
            for (int y = Math.Max(0, y0); y <= Math.Min(63, y1); y++)
            {
                if (!files.TryGetValue(x * 64 + y, out int file)) continue;
                long key = (long)c.World * 4096 + x * 64 + y;
                if (!native.Shown.ContainsKey(key))
                {
                    var at = TileBox(c, x, y);
                    if (Tile(key, file, () => TileTone(at)) is not { } picture) continue; // (still on its way from the game's files)
                    native.Add(key, picture, at);
                }
                wanted.Add(key);
            }
        return (a3, alphas);
    }

    // The minimap in the gaps: land no zone map covers gets the game's minimap of it, through a soft mask of the
    // gaps, tinted with the nearest zone's colour
    void ShowGaps(Continent c, HashSet<int> set, Rect seen, HashSet<long> wanted, ref int n)
    {
        var files = art.Minimap[c.World];
        var gaps = groups[c.Id].Gaps;
        var (x0, x1, y0, y1) = TileRange(c.Yards, OnContinent(c, seen));
        for (int x = Math.Max(0, x0); x <= Math.Min(63, x1); x++)
            for (int y = Math.Max(0, y0); y <= Math.Min(63, y1); y++)
            {
                if (n >= GapMax || !set.Contains(x * 64 + y) || !files.TryGetValue(x * 64 + y, out int file)) continue;
                n++;
                long key = (long)c.World * 4096 + x * 64 + y;
                if (!gaps.Shown.ContainsKey(key))
                {
                    var at = TileBox(c, x, y);
                    if (Tile(key + Gap, file, () => Tint(GapTone(at.X + at.Width / 2, at.Y + at.Height / 2))) is not { } picture) continue;
                    gaps.Add(key, picture, at);
                }
                wanted.Add(key);
            }
    }

    // A tile's picture, softened and tinted; null while the game's files still have it on its way
    BitmapSource? Tile(long key, int file, Func<(double R, double G, double B)> tint)
    {
        if (made.TryGetValue(key, out var picture)) return picture;
        if (tilePixels(file) is not { } pixels) return null;
        var (r, g, b) = tint();
        return made[key] = OpenMapGround.Recolored(pixels, MiniDesat, r, g, b).Bitmap();
    }

    // A tile's tint: the parchment's warmth, a quarter of the way to the colour of the zone under its middle, brought
    // up to full brightness
    (double R, double G, double B) TileTone(Rect at) =>
        Tint(zoneAt((at.X + at.Width / 2) / W, (at.Y + at.Height / 2) / H) is int zone && tones.TryGetValue(zone, out var tone)
            ? tone : DefaultTone);

    static (double R, double G, double B) Tint((double R, double G, double B) tone)
    {
        double top = Math.Max(Math.Max(tone.R, tone.G), Math.Max(tone.B, 1e-3));
        return (Paper.R + (tone.R / top - Paper.R) * ToneShare, Paper.G + (tone.G / top - Paper.G) * ToneShare,
            Paper.B + (tone.B / top - Paper.B) * ToneShare);
    }

    // The nearest zone's colour, looking a little way round a point in a gap (world units)
    (double R, double G, double B) GapTone(double x, double y)
    {
        foreach (double reach in GapReach)
            for (int k = 0; k <= (reach > 0 ? 7 : 0); k++)
            {
                double a = k * Math.PI / 4;
                if (zoneAt(x / W + Math.Cos(a) * reach, y / H + Math.Sin(a) * reach * 1.5) is int zone
                    && tones.TryGetValue(zone, out var tone))
                    return tone;
            }
        return DefaultTone;
    }

    /// <summary>
    /// The minimap tiles over a part of a continent's map (0 to 1), as Close.lua works them out: columns x (east),
    /// rows y (south), 0 to 63 on the map, from the game's X (north) and Y (west) about the middle of its 64 by 64.
    /// Not cut to the map: the count in view is what sets the copies' strengths.
    /// </summary>
    public static (int X0, int X1, int Y0, int Y1) TileRange(Assignment yards, Rect onContinent)
    {
        var (xa, ya) = yards.ToWorld(onContinent.Left, onContinent.Top);
        var (xb, yb) = yards.ToWorld(onContinent.Right, onContinent.Bottom);
        const double t = OpenMapArt.TileYards;
        return ((int)Math.Floor(32 - Math.Max(ya, yb) / t), (int)Math.Floor(32 - Math.Min(ya, yb) / t),
            (int)Math.Floor(32 - Math.Max(xa, xb) / t), (int)Math.Floor(32 - Math.Min(xa, xb) / t));
    }

    // A part of the world (world units) on a continent's map (0 to 1)
    static Rect OnContinent(Continent c, Rect seen) =>
        new((seen.X - c.Box.X) / c.Box.Width, (seen.Y - c.Box.Y) / c.Box.Height, seen.Width / c.Box.Width, seen.Height / c.Box.Height);

    // A minimap tile's box in world units
    static Rect TileBox(Continent c, int x, int y)
    {
        var t = OpenMapArt.MinimapTileOn(c.Yards, x, y);
        return new Rect(c.Box.X + t.X * c.Box.Width, c.Box.Y + t.Y * c.Box.Height, t.Width * c.Box.Width, t.Height * c.Box.Height);
    }

    static int Div(int a, int b) => (int)Math.Floor((double)a / b);

    static double Smooth(double x, (double From, double To) r)
    {
        double t = Math.Clamp((x - r.From) / (r.To - r.From), 0, 1);
        return t * t * (3 - 2 * t);
    }

    // One of OpenMap's textures (a mask: its alpha, none past the box), or null when the copy has none
    BitmapSource? Tex(string name) =>
        art.TexturePath(name + ".tga") != null ? Raster.Of(art.Texture(name + ".tga")).Bitmap() : null;
}
