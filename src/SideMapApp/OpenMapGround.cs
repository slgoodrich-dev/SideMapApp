using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SideMapApp;

/// <summary>
/// The ground under OpenMap's zone tiles, as OpenMap draws it (Map\Stitch.lua and Map\Chart.lua, MIT): the sea chart
/// round the world, the sea's colour and mottling, the world and continent art fading and muting as you zoom, the
/// continents' land kept as land, the gaps' blank paper and the coastal wave strokes. Translated from OpenMap's Lua:
/// the layers, their order and every number are its own. Everything is placed in world units (Azeroth's art px) on a
/// canvas the window lays over the shown map.
/// </summary>
sealed class OpenMapGround
{
    // Stitch.lua's zooms where each layer fades (zoom 1: the whole world in view), eased between the two
    static readonly (double From, double To) ContIn = (1.3, 1.7), WorldOut = (1.7, 2.2), WorldSeaOut = (4, 7),
        WorldCoastOut = (3, 5), DetailFade = (3, 4.5), DetailHint = (1.8, 3), MuteFade = (4, 7), SeaFade = (1.2, 1.9);
    const double DetailHintStrength = 0.3; // the zones' faint hint from further out
    const double BackMute = 0.92;          // how far the world / continent art fades as it mutes
    const double SeaReach = 1.5;           // how far past the world art the sea runs (world widths, each side)
    const double SeaTile = 128;            // the sea paper's tile, in continent-art px
    const double HatchW = 34, HatchH = 84; // the wave strokes' tile, the same
    const double SeaOctave = 4, HatchOctave = 7; // zoom where each starts halving, to keep its size on screen
    const double HatchAlpha = 0.6;
    const double GrainTile = 14;           // world units per parchment grain tile
    static readonly (double Size, double Offset, double Strength)[] GrainOctaves = [(1, 0, 0.55), (2.618, 0.37, 0.5)];
    static readonly (double Size, double Offset, double Alpha)[] PaperLayers = [(1, 0, 1), (2.618, 0.41, 0.5)]; // the gaps' paper
    static readonly (double R, double G, double B) LandTint = (0.96, 0.92, 0.84); // unmapped land, toward the parchment
    const double LandDesat = 0.25;
    const int SeaScale = 1415;             // the continent whose art sets the sea paper's scale: the Eastern Kingdoms
    const int Steps = 20;                  // the mutes and the world art's fades move in twentieths
    // The names: the continents' go as the zones (with their own names) come in, the seas' a little after
    static readonly (double From, double To) LabelsOut = (3, 4), SeaLabelsOut = (3.5, 5);
    const double NameCap = 0.69;           // Friz Quadrata's capital height, in font sizes
    const double NameSmall = 0.78;         // small capitals, to the capitals (as measured on the art)
    const double NameTrack = 0.1;          // the least letter spacing, in cap heights (a longer name in another language)
    const double NameSpace = 0.4;          // a word space, in cap heights (a name that doesn't fit the art's lines)
    static readonly (double Radius, double Strength)[] Halo = [(0.07, 1), (0.15, 0.45)]; // copies behind the ink, in cap heights
    const int HaloTaps = 8;
    const double InkAlpha = 0.9;           // (the art's ink lets a little of the paper through)

    /// <summary>A continent on the world: its map, its box on Azeroth's map (0 to 1), its art's size.</summary>
    public sealed record Continent(int Id, Rect Box, int ArtW, int ArtH);

    /// <summary>The sea chart's box in world units, when it's drawn: the view goes anywhere on it and no further.</summary>
    public Rect? ChartBox => pictures.Chart?.Box;

    /// <summary>
    /// Where the minimap in the gaps between zones goes (Close.lua): in the continents' frame, over the gaps' paper and
    /// under the zones' art.
    /// </summary>
    public Canvas GapMinimap { get; } = new();
    /// <summary>The zones' detail now by the zoom, 0 to 1 (the cities' banners go by it).</summary>
    public double Detail { get; private set; }
    /// <summary>The zones' detail as drawn: less as a cave surfaces. OpenMap's baked tiles are drawn at 1 - (1 - d)².</summary>
    public double ZoneDetail => Detail * (1 - 0.75 * under);

    readonly Pictures pictures;
    readonly double W, H;
    readonly Dispatcher dispatcher;
    // The layers that change with the zoom. The continents' frame's alpha (CONT_IN) is multiplied into each of its
    // layers, as a WoW frame's alpha goes into each texture on its own, not into the group as one picture.
    readonly List<Image> worldLand = new(), contLand = new(), contSea = new(), seaOut = new();
    readonly List<UIElement> landFill = new();
    Image? worldSea, worldCoast;
    readonly List<(Rectangle Rect, double Strength)> gapPaper = new();
    readonly List<(Rectangle Rect, double Strength)> grain = new();
    readonly Rectangle[] seaPaper = new Rectangle[4];
    readonly List<(Continent C, Rectangle[] Tex)> hatches = new();
    readonly List<(Image Name, bool Sea)> names = new();
    double contAlpha = -1, gapAlpha = -1, landNames = -1, seaNames = -1;
    double under; // how far a cave has surfaced (OpenMapClose): the world above it out of focus
    (double M, double Sm, double Wo, double Ws, double Wc) fades = (-1, -1, -1, -1, -1);
    // The muted art, recoloured off the UI thread for each twentieth of the mute; the last few kept
    int muteAsked = -1;
    readonly Dictionary<int, BitmapSource[]> muted = new();
    readonly Queue<int> mutedOrder = new();

    OpenMapGround(Pictures pictures, double w, double h, Dispatcher dispatcher)
    {
        this.pictures = pictures;
        (W, H) = (w, h);
        this.dispatcher = dispatcher;
    }

    /// <summary>
    /// Makes the ground's pictures from OpenMap's copied textures (a second or so; call it off the UI thread), for the
    /// world <paramref name="worldW"/> by <paramref name="worldH"/> units, its continents, and a view of the shape
    /// <paramref name="aspect"/> (the sea chart is laid out for it). <paramref name="gameArt"/>: a map's own art, under
    /// any of OpenMap's hand-cleaned tiles. <paramref name="font"/>: the game's font file, for the names (none without
    /// it); <paramref name="mapName"/>: a map's name in the game.
    /// </summary>
    public static Pictures Prepare(OpenMapArt art, OpenMapSettings settings, double worldW, double worldH,
        IReadOnlyList<Continent> continents, Func<int, Raster?> gameArt, double aspect, string? font, Func<int, string?> mapName) =>
        new(art, settings, worldW, worldH, continents, gameArt, aspect, font, mapName);

    /// <summary>
    /// Lays the ground's layers on <paramref name="layer"/> (empty, in world units), bottom to top, and the names on
    /// <paramref name="nameLayer"/> (the same, over the zones' art).
    /// </summary>
    public static OpenMapGround Build(Canvas layer, Canvas nameLayer, Pictures p)
    {
        var g = new OpenMapGround(p, p.W, p.H, layer.Dispatcher);
        g.Lay(layer);
        foreach (var (drawing, sea) in p.Names)
        {
            var bounds = drawing.Bounds;
            var name = new Image { Source = new DrawingImage(drawing), Stretch = Stretch.Fill, Width = bounds.Width, Height = bounds.Height };
            Canvas.SetLeft(name, bounds.X);
            Canvas.SetTop(name, bounds.Y);
            nameLayer.Children.Add(name);
            g.names.Add((name, sea));
        }
        return g;
    }

    void Lay(Canvas layer)
    {
        var p = pictures;
        var world = new Rect(0, 0, W, H);
        var reach = new Rect(-SeaReach * W, -SeaReach * H, (1 + 2 * SeaReach) * W, (1 + 2 * SeaReach) * H);
        // The sea chart's frame, under all of the art (Chart.lua)
        if (p.Chart is { } chart)
        {
            var back = Pattern(chart.Backdrop, chart.Box);
            Tile(back, chart.Box.X, chart.Box.Y, chart.BackdropTile, chart.BackdropTile);
            layer.Children.Add(back);
            foreach (var (picture, box) in chart.Pieces) layer.Children.Add(Picture(picture, box));
        }

        // The sea: its colour past the world art (without the chart), the world's and continents' sea colour fields,
        // the sea paper's mottling (Stitch.lua's root, BACKGROUND -8 to -1)
        if (p.Chart == null)
        {
            layer.Children.Add(Picture(p.FieldOut, reach));
            foreach (var mottle in new[] { p.SeaDark, p.SeaLight })
            {
                var outer = Pattern(mottle, reach);
                Tile(outer, 0, 0, SeaTile * p.SeaK, SeaTile * p.SeaK);
                layer.Children.Add(outer);
            }
        }
        layer.Children.Add(Picture(p.WorldField, world));
        foreach (var (field, c) in p.ContinentFields) layer.Children.Add(Picture(field, Units(c.Box)));
        for (int i = 0; i < 4; i++)
        {
            // dark, light, then the finer octave's dark and light; under the chart, only where its middle shows
            seaPaper[i] = Pattern(i % 2 == 0 ? p.SeaDark : p.SeaLight, p.Chart != null ? world : reach);
            if (p.Chart != null) seaPaper[i].OpacityMask = Mask(p.Middle!, world.Size);
            layer.Children.Add(seaPaper[i]);
        }

        // The world art as the backdrop: its land and coastal band, its open sea, its sea off the coasts; then the
        // continents' own sea past the world art's edges (without the chart)
        worldLand.Add(Picture(p.WorldLand.Bitmap(), world));
        worldSea = Picture(p.WorldSea, world);
        worldCoast = Picture(p.WorldCoast, world);
        layer.Children.Add(worldLand[0]);
        layer.Children.Add(worldSea);
        layer.Children.Add(worldCoast);
        foreach (var (outSea, c) in p.SeaOut)
        {
            var image = Picture(outSea, Units(c.Box));
            seaOut.Add(image);
            layer.Children.Add(image);
        }

        // The continents' frame (CONT_IN), its draw sublevels in order: the art (0), the wave strokes (1), the land
        // field (2), the gaps' paper (3, 4), the minimap in the gaps (5), the grain (6)
        var art = new Canvas();
        var strokes = new Canvas();
        var land = new Canvas();
        var gaps = new Canvas();
        var grains = new Canvas();
        foreach (var c in p.Continents)
        {
            var box = Units(c.C.Box);
            var landArt = Picture(c.Land.Bitmap(), box);
            var seaArt = Picture(c.Sea.Bitmap(), box);
            contLand.Add(landArt);
            contSea.Add(seaArt);
            art.Children.Add(landArt);
            art.Children.Add(seaArt);

            var tex = new Rectangle[2];
            for (int i = 0; i < 2; i++)
            {
                tex[i] = Pattern(p.Hatch, box);
                tex[i].OpacityMask = Mask(c.Coast, box.Size);
                strokes.Children.Add(tex[i]);
            }
            hatches.Add((c.C, tex));

            var field = Picture(c.LandField, box);
            land.Children.Add(field);
            landFill.Add(field);

            // the gaps: blank paper through a mask of where the land is, and the continent's wide fade
            if (c.Gaps.Count > 0)
            {
                var holder = new Canvas { Width = box.Width, Height = box.Height, OpacityMask = Mask(p.FeatherWide, box.Size) };
                Canvas.SetLeft(holder, box.X);
                Canvas.SetTop(holder, box.Y);
                foreach (var (gapMask, at) in c.Gaps)
                    foreach (var (size, offset, alpha) in PaperLayers)
                    {
                        // (fixed on the world, starting `offset` tiles in: the same pattern across every gap)
                        var paper = Pattern(p.Paper, new Rect(at.X - box.X, at.Y - box.Y, at.Width, at.Height));
                        double s = p.PaperTile * size;
                        Tile(paper, -offset * s, -offset * 1.7 * s, s, s, at.X, at.Y);
                        paper.OpacityMask = Mask(gapMask, at.Size);
                        holder.Children.Add(paper);
                        gapPaper.Add((paper, alpha));
                    }
                gaps.Children.Add(holder);
            }

            // the grain twice, at sizes and offsets that don't line up, measured from the continent's corner
            foreach (var (size, offset, strength) in GrainOctaves)
            {
                var g = Pattern(p.Grain, box);
                double s = GrainTile * size;
                Tile(g, box.X - offset * s, box.Y - offset * 1.7 * s, s, s);
                g.OpacityMask = Mask(c.GrainMask, box.Size);
                grains.Children.Add(g);
                grain.Add((g, strength));
            }
        }
        foreach (var canvas in new[] { art, strokes, land, gaps, GapMinimap, grains }) layer.Children.Add(canvas);
    }

    /// <summary>
    /// Fades and mutes the layers for OpenMap's zoom (1: the whole world in view), as Stitch.lua's S.SetZoom and
    /// S.SetSea do.
    /// </summary>
    public void SetZoom(double zoom)
    {
        double Smooth((double From, double To) r)
        {
            double t = Math.Clamp((zoom - r.From) / (r.To - r.From), 0, 1);
            return t * t * (3 - 2 * t);
        }
        static double Step(double x) => Math.Floor(x * Steps) / Steps;

        Detail = DetailHintStrength * Smooth(DetailHint) + (1 - DetailHintStrength) * Smooth(DetailFade);
        double cont = Smooth(ContIn);
        var now = (M: Step(Smooth(MuteFade)), Sm: Step(Smooth(SeaFade)), Wo: Step(Smooth(WorldOut)),
            Ws: Step(Smooth(WorldSeaOut)), Wc: Step(Smooth(WorldCoastOut)));
        bool contChanged = cont != contAlpha;
        contAlpha = cont;
        if (now != fades || contChanged)
        {
            fades = now;
            double back = 1 - BackMute * now.M;
            foreach (var image in worldLand) Fade(image, back * (1 - now.Wo));
            Fade(GapMinimap, cont);
            foreach (var image in contLand) Fade(image, cont * back);
            foreach (var image in contSea) Fade(image, cont * back * (1 - now.Sm));
            if (worldSea != null) Fade(worldSea, 1 - now.Ws);
            if (worldCoast != null) Fade(worldCoast, 1 - now.Wc);
            foreach (var image in seaOut) Fade(image, 1 - now.Ws);
            FadeLand();
            Mute((int)Math.Round(now.M * Steps));
        }
        if (ZoneDetail != gapAlpha || contChanged) FadeGaps();
        SetSea(zoom, Math.Max(0, Math.Max(now.Ws, now.Wc)), cont);

        // the names, in hundredths
        double land = Math.Round((1 - Smooth(LabelsOut)) * 100) / 100, sea = Math.Round((1 - Smooth(SeaLabelsOut)) * 100) / 100;
        if (land != landNames || sea != seaNames)
        {
            (landNames, seaNames) = (land, sea);
            foreach (var (name, isSea) in names) Fade(name, isSea ? sea : land);
        }
    }

    /// <summary>
    /// The world above a cave out of focus as it surfaces, 0 to 1 (Stitch.lua's S.SetUnderground): the zones' detail
    /// fades back to the continents' smooth land colours, which reads as a blur.
    /// </summary>
    public void SetUnderground(double t)
    {
        if (t == under) return;
        under = t;
        if (contAlpha < 0) return; // (no zoom yet)
        FadeLand();
        FadeGaps();
    }

    // The continents' land kept as land: as the backdrop mutes to sea, or a cave surfaces
    void FadeLand()
    {
        double a = contAlpha * Math.Max(fades.M, under);
        foreach (var part in landFill) Fade(part, a);
        foreach (var (rect, strength) in grain) Fade(rect, a * strength);
    }

    // The gaps' blank paper, with the zones' detail
    void FadeGaps()
    {
        gapAlpha = ZoneDetail;
        foreach (var (rect, alpha) in gapPaper) Fade(rect, contAlpha * gapAlpha * alpha);
    }

    // The sea paper's mottling and the coastal wave strokes: tiled at the continent art's scale, then halving each
    // time the zoom doubles past their octave's start, crossfading octave to octave, so they keep their size on
    // screen. m: how much shows, as the world art's sea goes.
    void SetSea(double zoom, double m, double cont)
    {
        static (double Div, double F) Octaves(double zoom, double from)
        {
            double o = Math.Max(0, Math.Log2(zoom / from));
            double n = Math.Floor(o);
            return (Math.Pow(2, n), o - n);
        }
        static double Shift(double k) => (k * 0.37) % 1; // an octave's own offset

        var (div, f) = Octaves(zoom, SeaOctave);
        double size = SeaTile * pictures.SeaK;
        int n = (int)Math.Round(Math.Log2(div));
        for (int i = 0; i < 2; i++)
        {
            Sea(seaPaper[i], size / div, m * (1 - f), Shift(n));
            Sea(seaPaper[i + 2], size / div / 2, m * f, Shift(n + 1));
        }
        (div, f) = Octaves(zoom, HatchOctave);
        foreach (var (c, tex) in hatches)
        {
            double k = c.Box.Width * W / c.ArtW, a = m * HatchAlpha;
            double sx = HatchW * k / div, sy = HatchH * k / div;
            Tile(tex[0], 0, 0, sx, sy);
            Fade(tex[0], cont * a * Math.Sqrt(1 - f));
            Tile(tex[1], 0, 0, sx / 2, sy / 2);
            Fade(tex[1], cont * a * Math.Sqrt(f));
        }

        // (the pattern fixed on the world, starting `shift` tiles in, a little further down than across)
        void Sea(Rectangle tex, double s, double alpha, double shift)
        {
            Tile(tex, -shift * s, -shift * 1.6 * s, s, s);
            Fade(tex, alpha);
        }
    }

    // The world and continent art's colour as it mutes (twentieths): desaturated 0.8 m, darkened 1 - 0.45 m and
    // warmed. Recoloured off the UI thread; it comes in a frame or two late, while the art is fading anyway.
    void Mute(int step)
    {
        if (step == muteAsked) return;
        muteAsked = step;
        if (muted.TryGetValue(step, out var ready))
        {
            ShowMuted(ready);
            return;
        }
        var sources = pictures.Muting;
        PictureThread.Run(() =>
        {
            double m = (double)step / Steps, c = 1 - 0.45 * m;
            return sources.Select(s => Recolored(s, 0.8 * m, c, c * 0.97, c * 0.92).Bitmap()).ToArray();
        }).ContinueWith(t =>
        {
            if (t.Exception != null)
            {
                Settings.LogError(t.Exception);
                return;
            }
            dispatcher.BeginInvoke(() =>
            {
                muted[step] = t.Result;
                mutedOrder.Enqueue(step);
                while (mutedOrder.Count > 4) muted.Remove(mutedOrder.Dequeue());
                if (muteAsked == step) ShowMuted(t.Result);
            });
        });
    }

    void ShowMuted(BitmapSource[] pictures)
    {
        int i = 0;
        foreach (var image in worldLand.Concat(contLand).Concat(contSea)) image.Source = pictures[i++];
    }

    // A box on Azeroth's map (0 to 1) in world units
    Rect Units(Rect box) => new(box.X * W, box.Y * H, box.Width * W, box.Height * H);

    static void Fade(UIElement e, double alpha)
    {
        e.Opacity = alpha;
        e.Visibility = alpha > 0.003 ? Visibility.Visible : Visibility.Collapsed; // (as Stitch.lua's Fade: gone, not drawn)
    }

    static Image Picture(BitmapSource picture, Rect at)
    {
        var image = new Image { Source = picture, Stretch = Stretch.Fill, Width = at.Width, Height = at.Height };
        Canvas.SetLeft(image, at.X);
        Canvas.SetTop(image, at.Y);
        return image;
    }

    // A rectangle filled with a picture repeated (REPEAT): Tile sets where the repeats lie
    internal static Rectangle Pattern(BitmapSource picture, Rect at)
    {
        var rect = new Rectangle
        {
            Width = at.Width, Height = at.Height,
            Fill = new ImageBrush(picture) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill },
        };
        Canvas.SetLeft(rect, at.X);
        Canvas.SetTop(rect, at.Y);
        return rect;
    }

    // A pattern's repeats: one starting at (x0, y0) in world units, each sx by sy. `left`, `top`: where the rectangle
    // lies when that isn't on the layer itself (in a holder). The brush starts them within a tile of the rectangle's
    // corner, at the same places: WPF draws a pattern whose first tile lies many tiles off in software, a few
    // milliseconds a frame for each one on screen.
    internal static void Tile(Rectangle rect, double x0, double y0, double sx, double sy, double? left = null, double? top = null)
    {
        var brush = (ImageBrush)rect.Fill;
        double x = x0 - (left ?? Canvas.GetLeft(rect)), y = y0 - (top ?? Canvas.GetTop(rect));
        var at = new Rect(x - Math.Floor(x / sx) * sx, y - Math.Floor(y / sy) * sy, sx, sy);
        if (brush.Viewport != at) brush.Viewport = at;
    }

    // A mask over an element's whole box (WoW's mask textures: their alpha)
    static Brush Mask(BitmapSource mask, Size size)
    {
        var brush = new ImageBrush(mask) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(size) };
        brush.Freeze();
        return brush;
    }

    /// <summary>WoW's SetDesaturation, then SetVertexColor: toward the pixel's grey, then each channel scaled.</summary>
    internal static Raster Recolored(Raster p, double desat, double r, double g, double b)
    {
        var o = new byte[p.Bgra.Length];
        Parallel.For(0, p.H, y => // (rows on every core: each pixel is its own)
        {
            for (int i = y * p.W * 4, end = i + p.W * 4; i < end; i += 4)
            {
                double pb = p.Bgra[i], pg = p.Bgra[i + 1], pr = p.Bgra[i + 2];
                double grey = 0.299 * pr + 0.587 * pg + 0.114 * pb;
                o[i] = (byte)Math.Round((pb + (grey - pb) * desat) * b);
                o[i + 1] = (byte)Math.Round((pg + (grey - pg) * desat) * g);
                o[i + 2] = (byte)Math.Round((pr + (grey - pr) * desat) * r);
                o[i + 3] = p.Bgra[i + 3];
            }
        });
        return new Raster(o, p.W, p.H);
    }

    /// <summary>The ground's pictures, made off the UI thread from OpenMap's copied textures.</summary>
    public sealed class Pictures
    {
        public double W { get; }
        public double H { get; }
        public double SeaK { get; } = 0.4;          // world units per continent-art px on the sea's scale continent
        public double PaperTile { get; }            // the gaps' paper: world units a tile
        public ChartPictures? Chart { get; }
        public BitmapSource? Middle { get; }        // the chart's middle: where the world's sea and art show over it
        public BitmapSource FieldOut { get; }
        public BitmapSource SeaDark { get; }
        public BitmapSource SeaLight { get; }
        public BitmapSource Hatch { get; }
        public BitmapSource Grain { get; }
        public BitmapSource Paper { get; }
        public BitmapSource FeatherWide { get; }
        public BitmapSource WorldField { get; }
        public List<(BitmapSource Field, Continent C)> ContinentFields { get; } = new();
        public Raster WorldLand { get; }
        public BitmapSource WorldSea { get; }
        public BitmapSource WorldCoast { get; }
        public List<(BitmapSource Sea, Continent C)> SeaOut { get; } = new();
        public List<ContinentPictures> Continents { get; } = new();
        /// <summary>The art that mutes, in the order it's drawn: the world's land, the continents' land, their sea.</summary>
        public Raster[] Muting { get; }
        /// <summary>The continents' and seas' names, lettered in world units; Sea: a sea's (it goes later).</summary>
        public List<(Drawing Drawing, bool Sea)> Names { get; } = new();

        public sealed record ContinentPictures(Continent C, Raster Land, Raster Sea, BitmapSource Coast, BitmapSource LandField,
            BitmapSource GrainMask, List<(BitmapSource Mask, Rect At)> Gaps);

        internal Pictures(OpenMapArt art, OpenMapSettings settings, double worldW, double worldH,
            IReadOnlyList<Continent> continents, Func<int, Raster?> gameArt, double aspect, string? font, Func<int, string?> mapName)
        {
            (W, H) = (worldW, worldH);
            Raster Tex(string name) => Raster.Of(art.Texture(art.TexturePath(name + ".tga") != null ? name + ".tga" : name + ".blp"));
            var featherWide = Tex("MapFeatherWide");
            FeatherWide = featherWide.Bitmap();
            SeaDark = Tex("MapSeaDark").Bitmap();
            SeaLight = Tex("MapSeaLight").Bitmap();
            FieldOut = Tex("MapSeaFieldOut").Bitmap();
            Hatch = Tex("MapHatch").Bitmap();
            Grain = Tex("MapGrain").Bitmap();
            Paper = Tex("MapPaper").Bitmap();
            foreach (var c in continents)
                if (c.Id == SeaScale) SeaK = c.Box.Width * W / c.ArtW;
            var edits = LuaData.Read(art.Data("ArtEdits.lua"), "ns.MapArtEdits");

            // The sea chart, and its middle: what the world's sea and art fade into it through
            Raster? middle = null;
            if (settings.Chart && LuaData.Read(art.Data("Chart.lua"), "ns.MapChart") is { } chartData)
            {
                Chart = ChartPictures.Make(chartData, art, continents, W, H, aspect, Tex);
                middle = Tex(@"MapChart\Middle");
                Middle = middle.Value.Bitmap();
            }
            var edge = middle ?? featherWide; // the world's fade at its edges: the chart's middle, or its own wide one

            // The world's sea colour field, and (without the chart) the continents'
            WorldField = Cut(Tex(@"MapSeaField\947"), edge).Bitmap();
            if (Chart == null)
                foreach (var c in continents)
                    if (art.TexturePath($@"MapSeaField\{c.Id}.tga") != null)
                        ContinentFields.Add((Cut(Tex($@"MapSeaField\{c.Id}"), featherWide).Bitmap(), c));

            // The world art: its land (mutes), its open sea (eased toward the chart's sea), its sea off the coasts
            var worldArt = Art(art, edits, 947, (int)W, (int)H, gameArt(947), Tex);
            WorldLand = Cut(worldArt, edge, Tex(@"MapBackLand\947"));
            var tint = Chart?.SeaTint;
            var worldSea = Cut(worldArt, edge, Tex(@"MapSeaOpen\947"));
            WorldSea = (tint is { } t ? Recolored(worldSea, t[3], t[0], t[1], t[2]) : worldSea).Bitmap();
            WorldCoast = Cut(worldArt, edge, Tex(@"MapSeaCoast\947")).Bitmap();

            var muting = new List<Raster> { WorldLand };
            var seas = new List<Raster>();
            var gapData = LuaData.Read(art.Data("Gaps.lua"), "ns.MapGaps");
            foreach (var c in continents)
            {
                var cArt = Art(art, edits, c.Id, c.ArtW, c.ArtH, gameArt(c.Id), Tex);
                if (Chart == null && art.TexturePath($@"MapSeaOut\{c.Id}.tga") != null)
                    SeaOut.Add((Cut(cArt, Tex($@"MapSeaOut\{c.Id}")).Bitmap(), c));
                var land = Cut(cArt, featherWide, Tex($@"MapBackLand\{c.Id}"));
                var sea = Cut(cArt, featherWide, Tex($@"MapSeaMask\{c.Id}"));
                muting.Add(land);
                seas.Add(sea);
                var landTex = Tex($@"MapLand\{c.Id}");
                var field = Cut(Recolored(landTex, LandDesat, LandTint.R, LandTint.G, LandTint.B), featherWide);
                var grainMask = Cut(new Raster(Enumerable.Repeat((byte)255, landTex.Bgra.Length).ToArray(), landTex.W, landTex.H),
                    featherWide, landTex);

                // the gaps between and around its zones: tiles `tile` world units square from its top left corner
                var gaps = new List<(BitmapSource, Rect)>();
                if (gapData?[c.Id] is LuaTable list && gapData["tile"] is double tile)
                {
                    PaperTile = gapData["paper"] is double paper ? paper : 0;
                    var nums = list.Nums();
                    var box = new Rect(c.Box.X * W, c.Box.Y * H, c.Box.Width * W, c.Box.Height * H);
                    for (int k = 0; k + 2 < nums.Length; k += 3)
                    {
                        string name = $@"MapGapLand\{c.Id}_{nums[k]}_{nums[k + 1]}";
                        if (PaperTile <= 0 || art.TexturePath(name + ".tga") == null) continue;
                        gaps.Add((Tex(name).Bitmap(), new Rect(box.X + nums[k] * tile, box.Y + nums[k + 1] * tile, tile, tile)));
                    }
                }
                Continents.Add(new ContinentPictures(c, land, sea, Tex($@"MapCoast\{c.Id}").Bitmap(), field.Bitmap(),
                    grainMask.Bitmap(), gaps));
            }
            muting.AddRange(seas);
            Muting = muting.ToArray();

            // The names, where Blizzard's art had them (OpenMap's copy of the art is cleaned of its own)
            if (font != null && LuaData.Read(art.Data("Labels.lua"), "ns.MapLabels") is { } labels)
            {
                var typeface = new GlyphTypeface(new Uri(font));
                foreach (var label in labels.List.OfType<LuaTable>())
                {
                    // the art's rectangle in world units: left, top, units per art px across and down
                    int map = (int)label.Num("map");
                    (double Left, double Top, double Sx, double Sy)? place = map == 947 ? (0, 0, 1, 1)
                        : continents.FirstOrDefault(c => c.Id == map) is { } c
                            ? (c.Box.X * W, c.Box.Y * H, c.Box.Width * W / c.ArtW, c.Box.Height * H / c.ArtH)
                            : null;
                    if (place is { } p) Names.Add((Letter(label, p, typeface, mapName), label["fade"] as string == "sea"));
                }
            }
        }

        // Stitch.lua's Letter: dark ink, small capitals under a capital starting each word, set wide across the art's
        // line, in a soft light halo (copies in two rings round each letter). The name's words go one to a line, as
        // the art sets them, or (another number of words) all on its widest line.
        static Drawing Letter(LuaTable label, (double Left, double Top, double Sx, double Sy) p, GlyphTypeface font,
            Func<int, string?> mapName)
        {
            var name = label.Table("name");
            string text = (name["map"] is double id ? mapName((int)id) : null) ?? name["text"] as string ?? "";
            var lines = label.Table("lines").List.OfType<LuaTable>().ToList();
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var sets = words.Length == lines.Count
                ? lines.Select((line, i) => (Line: line, Text: words[i])).ToList()
                : [(lines.MaxBy(l => l.Num(2) - l.Num(1))!, text)];
            var ink = new GeometryGroup { FillRule = FillRule.Nonzero };
            var halo = new GeometryGroup[Halo.Length * HaloTaps];
            for (int i = 0; i < halo.Length; i++) halo[i] = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var (line, lineText) in sets)
            {
                double left = p.Left + line.Num(1) * p.Sx, right = p.Left + line.Num(2) * p.Sx;
                double baseline = p.Top + line.Num(3) * p.Sy, cap = line.Num(4) * p.Sy;
                bool allSmall = line[5] is true; // (a line set all small is already measured at their size)
                var glyphs = new List<(ushort? Glyph, double Size, double W)>();
                double width = 0;
                bool wordStart = true;
                foreach (char ch in lineText)
                {
                    if (ch == ' ')
                    {
                        glyphs.Add((null, 0, NameSpace * cap));
                        width += NameSpace * cap;
                        wordStart = true;
                        continue;
                    }
                    if (!font.CharacterToGlyphMap.TryGetValue(char.ToUpperInvariant(ch), out ushort glyph)) continue;
                    double size = cap / NameCap * (wordStart || allSmall ? 1 : NameSmall);
                    double w = font.AdvanceWidths[glyph] * size;
                    glyphs.Add((glyph, size, w));
                    width += w;
                    wordStart = false;
                }
                int gaps = glyphs.Count - 1;
                double track = gaps > 0 ? Math.Max(NameTrack * cap, (right - left - width) / gaps) : 0;
                double x = (left + right) / 2 - (width + track * gaps) / 2;
                foreach (var (glyph, size, w) in glyphs)
                {
                    if (glyph is ushort g)
                    {
                        var outline = font.GetGlyphOutline(g, size, size);
                        ink.Children.Add(At(outline, x, baseline));
                        for (int r = 0; r < Halo.Length; r++)
                            for (int k = 0; k < HaloTaps; k++)
                            {
                                double angle = (double)k / HaloTaps * 2 * Math.PI, radius = Halo[r].Radius * cap;
                                halo[r * HaloTaps + k].Children.Add(At(outline, x + radius * Math.Cos(angle), baseline + radius * Math.Sin(angle)));
                            }
                    }
                    x += w + track;
                }
            }
            var inkColor = label.Table("ink").Nums();
            var glowColor = label.Table("glow").Nums();
            double glowA = label.Num("glowA");
            var drawing = new DrawingGroup();
            for (int i = 0; i < halo.Length; i++)
                drawing.Children.Add(new GeometryDrawing(Ink(glowColor, Math.Min(1, Halo[i / HaloTaps].Strength * glowA / HaloTaps * 2)), null, halo[i]));
            drawing.Children.Add(new GeometryDrawing(Ink(inkColor, InkAlpha), null, ink));
            drawing.Freeze();
            return drawing;

            static Geometry At(Geometry outline, double x, double y) =>
                new GeometryGroup { Children = { outline }, Transform = new TranslateTransform(x, y) };
            static Brush Ink(double[] c, double alpha) =>
                new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 255), (byte)c[0], (byte)c[1], (byte)c[2]));
        }

        // A map's art: its own (the game's), with OpenMap's hand-cleaned tiles (ns.MapArtEdits) in their place: 256 px
        // tiles, row-major from 1, cut at the art's edge
        static Raster Art(OpenMapArt art, LuaTable? edits, int map, int w, int h, Raster? game, Func<string, Raster> tex)
        {
            var px = new byte[w * h * 4];
            if (game is { } own && own.W == w && own.H == h) Buffer.BlockCopy(own.Bgra, 0, px, 0, px.Length);
            int cols = (w + 255) / 256;
            if (edits?[map] is LuaTable list)
                foreach (int n in list.Nums().Select(x => (int)x))
                {
                    var tile = tex($@"MapArt\{map}_{n}");
                    int x0 = (n - 1) % cols * 256, y0 = (n - 1) / cols * 256;
                    int cw = Math.Min(tile.W, w - x0);
                    for (int y = 0; y < tile.H && y0 + y < h; y++)
                        Buffer.BlockCopy(tile.Bgra, y * tile.W * 4, px, ((y0 + y) * w + x0) * 4, cw * 4);
                }
            return new Raster(px, w, h);
        }
    }

    /// <summary>
    /// A picture with its alpha cut by masks laid over the same rectangle (WoW's mask textures, CLAMPTOBLACKADDITIVE:
    /// their alpha, sampled smoothly).
    /// </summary>
    static Raster Cut(Raster picture, params Raster[] masks)
    {
        var o = (byte[])picture.Bgra.Clone();
        Parallel.For(0, picture.H, y => // (rows on every core: each pixel is its own)
        {
            double v = (y + 0.5) / picture.H;
            for (int x = 0; x < picture.W; x++)
            {
                double u = (x + 0.5) / picture.W, a = o[(y * picture.W + x) * 4 + 3];
                foreach (var m in masks) a *= m.Alpha(u, v);
                o[(y * picture.W + x) * 4 + 3] = (byte)Math.Round(a);
            }
        });
        return new Raster(o, picture.W, picture.H);
    }

    /// <summary>
    /// The sea chart round the world (Chart.lua: Santiago Reyes's sea, ornaments and frame, laid out for the window's
    /// shape), as pictures placed in world units, in drawing order.
    /// </summary>
    public sealed class ChartPictures
    {
        public required BitmapSource Backdrop { get; init; }
        public required Rect Box { get; init; }          // the chart, in world units
        public required double BackdropTile { get; init; } // world units per repeat of the dark ground
        public required List<(BitmapSource Picture, Rect Box)> Pieces { get; init; }
        public required double[] SeaTint { get; init; }   // the world's open sea eased toward his: r, g, b, desaturation

        internal static ChartPictures Make(LuaTable d, OpenMapArt art, IReadOnlyList<Continent> continents, double W, double H,
            double aspect, Func<string, Raster> tex)
        {
            double size = d.Num("size");
            var world = d.Table("world").Nums();
            double pad = d.Num("pad"), edge = d.Num("edge"), seam = d.Num("seam");
            var cut = d.Table("cut").Nums();

            // his sheet on the world: sheet px = A * world unit + B (C down). His two continent pictures are the game's
            // continent maps whole, so their boxes against the maps' own rectangles place it
            double a = 0, bx = 0, by = 0;
            int n = 0;
            foreach (var (key, value) in d.Table("continents").Keys)
            {
                if (key is not double id || value is not LuaTable boxTable || continents.FirstOrDefault(c => c.Id == (int)id) is not { } c)
                    continue;
                var box = boxTable.Nums();
                double ax = (box[2] - box[0]) / (c.Box.Width * W), ay = (box[3] - box[1]) / (c.Box.Height * H);
                a += ax + ay;
                bx += box[0] - c.Box.X * W * ax;
                by += box[1] - c.Box.Y * H * ay;
                n++;
            }
            if (n == 0) throw new InvalidDataException("the sea chart's continents aren't on this world");
            a /= 2 * n;
            bx /= n;
            by /= n;
            double s = d["scale"] as double? ?? 1;
            double cx = bx + a * W / 2, cy = by + a * H / 2;
            double pa = a * s, pb = cx - a * s * W / 2, pc = cy - a * s * H / 2;

            // the chart's size for the window's shape
            double ww = world[2] - world[0], wh = world[3] - world[1];
            double cw = ww + 2 * pad, ch = wh + 2 * pad;
            if (cw / ch < aspect) cw = ch * aspect;
            else ch = cw / aspect;
            double wx0 = (cw - ww) / 2, wy0 = (ch - wh) / 2;
            double dx = wx0 - world[0], dy = wy0 - world[1];
            Rect Put(double x0, double y0, double x1, double y1) =>
                new(new Point((x0 - dx - pb) / pa, (y0 - dy - pc) / pa), new Point((x1 - dx - pb) / pa, (y1 - dy - pc) / pa));

            var pieces = new List<(BitmapSource, Rect)>();
            var feather = tex("MapFeather");
            // the paper: each cut of his, fading in over the ones before (SeamX / SeamY over its fade, their edge carried
            // on past it)
            var paperTex = tex(@"MapChart\Paper");
            var pu = d.Table("paper").Nums();
            var seamX = tex(@"MapChart\SeamX");
            var seamY = tex(@"MapChart\SeamY");
            var xs = Axis(cw);
            var ys = Axis(ch);
            bool majorX = xs.Count >= ys.Count;
            var cuts = new List<(int Level, BitmapSource Picture, Rect Box)>();
            for (int i = 0; i < xs.Count; i++)
                for (int j = 0; j < ys.Count; j++)
                {
                    var (x, y) = (xs[i], ys[j]);
                    int level = majorX ? i * ys.Count + j : j * xs.Count + i;
                    var crop = Crop(paperTex, x.S0 / size * pu[0], y.S0 / size * pu[1], x.S1 / size * pu[0], y.S1 / size * pu[1]);
                    double dw = x.D1 - x.D0, dh = y.D1 - y.D0;
                    var faded = Shade(crop, (u, v) =>
                        (x.Fade > 0 ? seamX.Alpha(u * dw / x.Fade, v, clamp: true) : 1)
                        * (y.Fade > 0 ? seamY.Alpha(u, v * dh / y.Fade, clamp: true) : 1));
                    cuts.Add((level, faded.Bitmap(), Put(x.D0, y.D0, x.D1, y.D1)));
                }
            pieces.AddRange(cuts.OrderBy(c => c.Level).Select(c => (c.Picture, c.Box)));

            // the lines, soft at the chart's edge (MapFeather over the whole chart); the ornaments; the frame
            (BitmapSource, Rect) Piece(string name, double x0, double y0, double x1, double y1, double u, double v, bool soft)
            {
                var crop = Crop(tex(@"MapChart\" + name), 0, 0, u, v);
                if (soft)
                    crop = Shade(crop, (cu, cv) => feather.Alpha((x0 + cu * (x1 - x0)) / cw, (y0 + cv * (y1 - y0)) / ch));
                return (crop.Bitmap(), Put(x0, y0, x1, y1));
            }
            var web = d.Table("web").Nums();
            pieces.Add(Piece("Web", dx, dy, dx + size, dy + size, web[0], web[1], true));

            var place = Pick(d.Table("layouts"), aspect);
            var ornaments = d.Table("ornaments").List.Cast<LuaTable>().Select(o => o.Nums()).ToList();
            var moved = new Dictionary<int, (double X, double Y, double Scale, double Ox, double Oy)>();
            var ornamentPieces = new List<(BitmapSource, Rect)>();
            for (int k = 1; k <= ornaments.Count; k++)
            {
                var orn = ornaments[k - 1];
                var p = ((LuaTable)place.List[k]!).Nums();
                if (p[4] <= 0) continue;
                double x = p[0] == 0 ? p[1] : p[0] == 1 ? wx0 + p[1] : cw - p[1];
                double y = p[2] == 0 ? p[3] : p[2] == 1 ? wy0 + p[3] : ch - p[3];
                double sc = p[4];
                ornamentPieces.Add(Piece("Ornament" + k, x, y, x + (orn[2] - orn[0]) * sc, y + (orn[3] - orn[1]) * sc, orn[4], orn[5], false));
                moved[k] = (x, y, sc, orn[0], orn[1]);
            }
            var rays = d.Table("rays").List.Cast<LuaTable>().Select(r => r.Nums()).ToList();
            var roses = d.Table("roses").List.Cast<LuaTable>().Select(r => r.Nums()).ToList();
            for (int k = 0; k < rays.Count && k < roses.Count; k++)
            {
                var (r, rose) = (rays[k], roses[k]);
                if (!moved.TryGetValue((int)rose[0], out var m)) continue;
                // (the rose's centre, where its rays meet, carried with it; the rays keep their size)
                double mx = m.X + (rose[1] - m.Ox) * m.Scale - rose[1], my = m.Y + (rose[2] - m.Oy) * m.Scale - rose[2];
                pieces.Add(Piece("Rays" + (k + 1), r[0] + mx, r[1] + my, r[2] + mx, r[3] + my, r[4], r[5], true));
            }
            pieces.AddRange(ornamentPieces);
            var frame = d.Table("frame").List.Cast<LuaTable>().Select(f => f.Nums()).ToList();
            for (int k = 0; k < frame.Count; k++)
            {
                // each in its own corner of the chart, at its scale about the corner
                var f = frame[k];
                bool right = (f[0] + f[2]) / 2 > size / 2, bottom = (f[1] + f[3]) / 2 > size / 2;
                double fcx = right ? size : 0, fcy = bottom ? size : 0, fx = right ? cw - size : 0, fy = bottom ? ch - size : 0;
                double sc = f[6];
                pieces.Add(Piece("Frame" + (k + 1), fcx + (f[0] - fcx) * sc + fx, fcy + (f[1] - fcy) * sc + fy,
                    fcx + (f[2] - fcx) * sc + fx, fcy + (f[3] - fcy) * sc + fy, f[4], f[5], false));
            }

            return new ChartPictures
            {
                Backdrop = tex(@"MapChart\Backdrop").Bitmap(),
                Box = Put(0, 0, cw, ch),
                BackdropTile = 1024 / pa,
                Pieces = pieces,
                SeaTint = d["seaTint"] is LuaTable tint ? tint.Nums() : [1, 1, 1, 0],
            };

            // one axis of the chart, n px long: cuts (his sheet's S0..S1 to the chart's D0..D1, fading in over the one
            // before by Fade). His torn-edge strip at each end, cuts from inside his paper between
            List<(double S0, double S1, double D0, double D1, double Fade)> Axis(double length)
            {
                double xFade = Math.Min(seam, length / 3), pe = cut[0], pi = cut[1];
                if (length <= 2 * pe - xFade)
                {
                    double half = (length + xFade) / 2;
                    return [(0, half, 0, half, 0), (size - half, size, length - half, length, xFade)];
                }
                int k = 1;
                while (2 * pe + k * pi - (k + 1) * xFade < length) k++;
                double piece = (length - 2 * pe + (k + 1) * xFade) / k;
                var o = new List<(double, double, double, double, double)> { (0, pe, 0, pe, 0) };
                double at = pe - xFade;
                for (int i = 1; i <= k; i++)
                {
                    double s0 = edge + (size - 2 * edge - piece) * (i * 0.618 % 1);
                    o.Add((s0, s0 + piece, at, at + piece, xFade));
                    at += piece - xFade;
                }
                o.Add((size - pe, size, at, at + pe, xFade));
                return o;
            }
        }

        // the worked-out layout nearest the window's shape (by ratio)
        static LuaTable Pick(LuaTable layouts, double aspect) =>
            layouts.List.Cast<LuaTable>().MinBy(row => Math.Abs(Math.Log(row.Num(1) / aspect)))!;

        // the part u0..u1, v0..v1 (0 to 1) of a picture
        static Raster Crop(Raster p, double u0, double v0, double u1, double v1)
        {
            int x0 = (int)Math.Round(u0 * p.W), y0 = (int)Math.Round(v0 * p.H);
            int w = Math.Max(1, (int)Math.Round(u1 * p.W) - x0), h = Math.Max(1, (int)Math.Round(v1 * p.H) - y0);
            var o = new byte[w * h * 4];
            for (int y = 0; y < h; y++) Buffer.BlockCopy(p.Bgra, ((y0 + y) * p.W + x0) * 4, o, y * w * 4, w * 4);
            return new Raster(o, w, h);
        }

        // a picture's alpha times a mask given as a function of the place across it (0 to 1)
        static Raster Shade(Raster p, Func<double, double, double> mask)
        {
            var o = (byte[])p.Bgra.Clone();
            Parallel.For(0, p.H, y => // (rows on every core: each pixel is its own)
            {
                for (int x = 0; x < p.W; x++)
                {
                    int i = (y * p.W + x) * 4 + 3;
                    o[i] = (byte)Math.Round(o[i] * mask((x + 0.5) / p.W, (y + 0.5) / p.H));
                }
            });
            return new Raster(o, p.W, p.H);
        }
    }
}

/// <summary>A picture's pixels, top-down BGRA.</summary>
public readonly record struct Raster(byte[] Bgra, int W, int H)
{
    public static Raster Of((byte[] Bgra, int W, int H) p) => new(p.Bgra, p.W, p.H);

    /// <summary>
    /// The alpha (0 to 1) at (u, v) across the picture (0 to 1), blended between its pixels as WoW's filtering does.
    /// Past its edges: none (CLAMPTOBLACKADDITIVE), or with <paramref name="clamp"/> its edge's (CLAMP).
    /// </summary>
    public double Alpha(double u, double v, bool clamp = false)
    {
        if (!clamp && (u < 0 || u > 1 || v < 0 || v > 1)) return 0;
        double x = Math.Clamp(u * W - 0.5, 0, W - 1), y = Math.Clamp(v * H - 0.5, 0, H - 1);
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, W - 1), y1 = Math.Min(y0 + 1, H - 1);
        double fx = x - x0, fy = y - y0;
        double a = Bgra[(y0 * W + x0) * 4 + 3], b = Bgra[(y0 * W + x1) * 4 + 3];
        double c = Bgra[(y1 * W + x0) * 4 + 3], d = Bgra[(y1 * W + x1) * 4 + 3];
        return ((a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy) / 255;
    }

    /// <summary>The pixels as a picture to draw, frozen so any thread can hand it on.</summary>
    public BitmapSource Bitmap()
    {
        var bitmap = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, Bgra, W * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
