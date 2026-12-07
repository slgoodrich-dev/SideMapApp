using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SideMapApp;

public partial class MainWindow : Window
{
    const double ArrowBase = 1002; // map width the arrow is sized for; bigger map art scales it up to match
    static readonly TimeSpan Stale = TimeSpan.FromSeconds(1.5); // no strip for this long: the game is gone or covered
    static readonly TimeSpan IdleReturn = TimeSpan.FromSeconds(30); // browsing, mouse off the app this long: back to you
    const double Jump = 0.02; // a move over 2% of the map's width in one update snaps: even a flight path covers under 0.5%
    const double ZoomStep = 1.25; // a quarter more each wheel notch
    const double ZoomGlide = 0.07; // seconds: the wheel's zoom glides there, two thirds of the way in this long
    const double CatchUp = 0.12; // seconds: the map glides over to you, when you're off the middle, two thirds in this long
    static readonly TimeSpan FrameCreep = TimeSpan.FromTicks(10); // a microsecond a frame: the frames' clock may drift from the app's this fast
    const double DragStart = 4; // the mouse moves this far with the button down before a click turns into a drag
    const int IconChoices = 65535; // no map: the addon sends your Questie options' pin pictures under this number
    const int Pictures = 65534; // nor this: the townsfolk pins' pictures
    const int PlayerInfo = 65533; // nor this: your level and Fishing rank
    const int ExploredInfo = 65532; // nor this: the pieces of each zone's map you've explored
    const int DungeonInfo = 65531; // nor this: the dungeon you're in, from ForeverDungeonJournal's map of it
    const double Reach = 0.5; // with OpenMap's art, a zone pans this far past its edges (of its size), into its neighbours
    static readonly Brush Gold = Frozen(Color.FromRgb(0xFF, 0xD2, 0x4D)), Dim = Frozen(Color.FromRgb(0x8C, 0x8C, 0x8C));
    static readonly Brush RoundFade = MakeRoundFade();
    // The game's quest colors, for a zone's levels against yours; and OpenMap's for its fishing.
    static readonly Brush Red = Frozen(Color.FromRgb(255, 26, 26)), Orange = Frozen(Color.FromRgb(255, 128, 64)),
        Yellow = Frozen(Color.FromRgb(255, 209, 0)), Green = Frozen(Color.FromRgb(64, 191, 64)),
        Gray = Frozen(Color.FromRgb(128, 128, 128)), FishGreen = Frozen(Color.FromRgb(64, 255, 64)),
        FishRed = Frozen(Color.FromRgb(255, 64, 64));
    static readonly Color FogColor = Color.FromRgb(13, 15, 20); // OpenMap's unexplored shade: dark, a little blue
    // /sidemap unexplored, without OpenMap: that shade at 35%, lighter than OpenMap's "dim" (62%)
    static readonly Color UnexploredShade = Color.FromArgb(89, FogColor.R, FogColor.G, FogColor.B);

    /// <summary>A pin on the shown map: the pin, the map and set it came in, and where it lands on the shown map.</summary>
    sealed record Drawn(Pin Pin, int Map, int Set, double X, double Y, double Size,
        List<(string Title, string Detail)>? Lines = null, string? Picture = null, double Angle = 0, int? Goes = null,
        Point? Arrive = null);

    // EllesmereUI's bold chevron, for the zone exits: under the AddOns folder.
    const string ExitChevron = @"EllesmereUI\media\icons\right-arrow.png";

    // The places' pictures: the game's own, as EllesmereUI's Map Markers draws them.
    static string PictureFor(string kind) => kind switch
    {
        "zeppelin" => "a:vehicle-air-horde",
        "airship" or "skycutter" => "a:vehicle-air-alliance",
        "tram" => "a:vehicle-alliancecart",
        "portal" => "a:mageportalalliance",
        "raid" => "a:raid",
        "dungeon" => "a:dungeon",
        _ => "a:flightmasterferry", // a boat
    };

    readonly ArrowMotion motion = new();
    readonly PinBoard board = new();
    readonly List<Drawn> drawn = new(); // the pins on the map in drawing order, to find the one under the mouse
    readonly Dictionary<string, (byte[] Alpha, int W, int H)> lands = new(); // land outlines, by file, as they're needed
    MapTree tree = new([]);
    Places places = Places.None; // dungeon doors, docks and routes, from the game's tables and EllesmereUI's data
    List<EllesmereTravel.Exit> exits = []; // where roads leave each zone, from EllesmereUI's data
    QuestieArt? art;
    OpenMapArt? openMap; // OpenMap's stitched zone art while it's drawn: copied, and on in game; null otherwise
    OpenMapArt? openMapCopy; // the same, once copied, drawn or not
    bool openMapMissing; // no OpenMap art at all (never copied)
    bool openMapOff; // the game says OpenMap is off: not loaded, or /sidemap openmap
    bool GameMap => openMapMissing || openMapOff; // zones as the game's map draws them, unexplored land bare
    bool showUnexplored; // /sidemap unexplored in game: unexplored land shown too, shaded (without OpenMap)
    bool pluginDoors, pluginTravel; // a HandyNotes plugin on in game shows dungeon doors, or travel: SideMap's own stay off
    DungeonMap? dungeon; // the dungeon you're in, while ForeverDungeonJournal maps it: shown in place of the map
    int dungeonFloor = 1;
    readonly List<(DungeonMark Mark, Rect Place)> dungeonMarks = []; // the floor's bosses and entrance, for the tip
    OpenMapSettings openMapSettings = OpenMapSettings.Defaults; // your OpenMap settings that change how its map looks
    OpenMapGround? ground; // the ground under OpenMap's tiles, as OpenMap draws it
    StitchView? stitch;
    GamePictures? gamePictures;
    Dictionary<int, Assignment> worlds = []; // each continent's stretch of its world, for the minimap's tiles
    OpenMapClose? close; // the minimap's detail over OpenMap's art, as OpenMap draws it
    readonly Dictionary<(int Zone, int N), BitmapSource> fogPictures = new();
    Dictionary<int, HashSet<(int X, int Y)>> explored = []; // zone = the places of its pieces you've explored
    readonly Dictionary<int, BitmapSource> exploredPictures = new(); // zone = its art with only that, till you explore more
    int? playerLevel, fishingRank;
    bool centered = true; // following: you stay in the middle, until a drag looks elsewhere
    bool catchingUp; // the map is gliding over to put you in the middle
    Point? playerAt; // where you are on your map, when the game says
    int worldMap; // Azeroth: the map OpenMap's tiles are laid over
    MapRect? stitchBox; // the shown map's box on Azeroth's map, while OpenMap's art is drawn on it
    readonly List<(int Id, double Width, Image City)> cityTops = new(); // cities over the tiles: their width on the shown map
    readonly List<(double CityWidth, Image Banner, bool GivesWay)> cityBanners = new(); // the zones' banners for them
    readonly Dictionary<int, Brush> cityCuts = new(); // OpenMap's outline for a city's own map, as a mask
    bool noQuestie;
    readonly System.Diagnostics.Stopwatch time = System.Diagnostics.Stopwatch.StartNew();
    bool animating;

    readonly Settings settings = Settings.Load();
    readonly StripWatcher watcher = new();
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly Lru<string, BitmapImage> pictures = new(16); // maps' own art, the 16 used last (a map's is 2 MB or so)
    string folder = ""; // where this build's map pictures are; empty until they're ready
    DateTime lastGood = DateTime.MinValue;
    string? problem; // something to fix, shown in place of the live/waiting line
    string? busy; // what the app is doing meanwhile, shown the same way
    string? oldAddon; // the addon in the game is older than this app: shown while its strips keep coming

    int shownMap = -1;
    int playerMap; // your map at the last update; 0 when the game gives none
    bool following = true; // the shown map is yours and changes with you; browsing elsewhere stops it
    DateTime? mouseLeft = DateTime.Now; // when the mouse left the window; null while it's over it
    double zoom = 1; // 1 shows the whole map
    Vector pan; // how far the zoomed map is moved, in map units
    double zoomLeft; // the wheel's zoom still to glide through, as a power of e
    Point zoomAround; // where the wheel turned, on the map box
    TimeSpan lastGlide, lastFrame; // the frames the glides were last moved for
    TimeSpan? frameClock; // the app's clock less the frames' own, the least seen: a frame's time on the app's clock is its own plus this
    Refreshes? refreshes; // the window's monitor's, where Windows can tell them: a frame is drawn after each
    bool wpfFrames; // WPF's frames are drawn instead
    TimeSpan wpfFrame; // the last of them
    int frameWaiting; // a frame is waiting to be drawn (1)
    bool gliding;
    readonly ScaleTransform pinScale = new(); // the pins keep their size on screen as the zoom glides
    double pinZoom = 1; // the zoom the pins were drawn at
    Point? pressedAt; // where the left button went down on the map, while it's down
    bool dragging;
    Vector panAtPress;
    Point? mouse; // where the mouse is on the map, in map units; null when it's off the map
    Point mouseInTipSpace;
    (MapEntry Map, MapRect Box)? hovered; // the map under the mouse that a click would open, lit up, and where it sits

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            Restore();
            WatchRefreshes();
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(OnMessage);
        };
        LocationChanged += (_, _) => WatchRefreshes();
        Loaded += async (_, _) => await Start();
        Closing += (_, _) => Remember();
        Closed += (_, _) =>
        {
            watcher.Dispose();
            refreshes?.Dispose();
        };
        clock.Tick += (_, _) => Tick();
        clock.Start();
        MouseEnter += (_, _) => mouseLeft = null;
        MouseLeave += (_, _) => mouseLeft = DateTime.Now;
        BackToMe.Click += (_, _) => FindMe();

        // Windows sends mouse moves to the window under the mouse, focused or not, so hovering works with the game in
        // front. A click does bring the app to the front.
        MapBox.MouseMove += (_, e) => MouseMoved(e);
        MapBox.MouseLeave += (_, _) =>
        {
            mouse = null;
            UpdateHover();
            UpdatePointer();
        };
        MapBox.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) FindMe();
        };
        DungeonBox.MouseMove += (_, e) =>
        {
            mouseInTipSpace = e.GetPosition(TipSpace);
            ShowDungeonTip(e.GetPosition(DungeonCanvas));
        };
        DungeonBox.MouseLeave += (_, _) => ShowDungeonTip(null);
        // (a smooth wheel or touchpad sends parts of a notch)
        MapBox.MouseWheel += (_, e) => GlideBy(e.Delta / 120.0, e.GetPosition(MapBox));
        MapBox.SizeChanged += (_, _) => UpdateTiles(); // a bigger window can want finer tiles
        MapBox.MouseLeftButtonDown += (_, e) =>
        {
            pressedAt = e.GetPosition(MapBox);
            panAtPress = pan;
            dragging = false;
            MapBox.CaptureMouse();
        };
        MapBox.MouseLeftButtonUp += (_, e) =>
        {
            MapBox.ReleaseMouseCapture();
            bool click = pressedAt != null && !dragging, dragged = dragging;
            pressedAt = null;
            dragging = false;
            if (dragged) TakeZoneInView();
            if (!click) return;
            // A zone exit: on into the next zone. A dock: over to where it sails, at its other end.
            if (mouse is { } at && TopPin(at) is { Goes: int to } pin)
            {
                following = to == playerMap;
                ShowMap(to, pin.Arrive is { } there ? new Rect(there.X - 0.25, there.Y - 0.25, 0.5, 0.5) : null);
            }
            else if (hovered is { } target) Open(target.Map.Id);
        };
        MapBox.MouseRightButtonUp += (_, _) =>
        {
            if (tree[shownMap] is { } map && tree[map.Parent] != null) Open(map.Parent);
        };
    }

    // Opens where it was last closed. The first time, or if that spot is off every monitor now: a window sized to
    // the map on the rightmost portrait monitor.
    void Restore()
    {
        var handle = new WindowInteropHelper(this).Handle;
        Placement.DarkTitleBar(handle);
        var monitors = Monitors.All();
        var spot = settings.Window;
        if (spot == null || !Monitors.Shows(monitors, spot))
            spot = Placement.FirstSpot(Monitors.Choose(monitors, settings.Monitor));
        Placement.Apply(handle, spot);
        if (render != null) // (the same size, off every screen)
        {
            ShowActivated = false;
            ShowInTaskbar = false;
            Left = -30000;
        }
    }

    void Remember()
    {
        if (render != null) return;
        settings.Window = Placement.Read(new WindowInteropHelper(this).Handle);
        settings.Save();
    }

    // A check's picture: SideMap.exe --render <map> <zoom> <x> <y> <file.png> draws that map at that zoom around (x, y)
    // on it (0 to 1), off screen, at the size the window was last left, saves it once the art is in, and closes. It
    // doesn't read the game or move the window.
    readonly (int Map, double Zoom, double X, double Y, string File)? render = RenderArgs(Environment.GetCommandLineArgs());

    static (int, double, double, double, string)? RenderArgs(string[] a)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        return a.Length == 7 && a[1] == "--render" && int.TryParse(a[2], out int map)
            && double.TryParse(a[3], c, out double z) && double.TryParse(a[4], c, out double x) && double.TryParse(a[5], c, out double y)
            ? (map, z, x, y, a[6])
            : null;
    }

    async Task Render((int Map, double Zoom, double X, double Y, string File) r)
    {
        following = false;
        ShowMap(r.Map, new Rect(r.X - 0.5 / r.Zoom, r.Y - 0.5 / r.Zoom, 1 / r.Zoom, 1 / r.Zoom));
        await Task.Delay(TimeSpan.FromSeconds(8)); // (the tiles and the minimap's pictures come in from other threads)
        var dpi = VisualTreeHelper.GetDpi(this);
        var size = new Size(MapBox.ActualWidth, MapBox.ActualHeight);
        var bitmap = new RenderTargetBitmap((int)(size.Width * dpi.DpiScaleX), (int)(size.Height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var drawn = new DrawingVisual(); // (through a brush: rendered itself, the map would sit as far down as it is in the window)
        using (var dc = drawn.RenderOpen())
        {
            dc.DrawRectangle(Background, null, new Rect(size)); // (what shows through the map on screen)
            dc.DrawRectangle(new VisualBrush(MapBox), null, new Rect(size));
        }
        bitmap.Render(drawn);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(r.File)) png.Save(file);
        Close();
    }

    async Task Start()
    {
        try
        {
            string build = GameData.InstalledBuild(settings.GamePath);
            var index = GameData.Load(build);
            if (index == null)
            {
                var progress = new Progress<string>(text => Status.Text = text + "…");
                index = await PictureThread.Run(() => GameData.Build(settings.GamePath, progress));
            }
            tree = new MapTree(index.Maps);
            places = index.Places ?? Places.None;
            worlds = index.Worlds ?? [];
            // EllesmereUI's docks, placed by hand on Forever's maps, over the tables' where it's installed
            var addOns = System.IO.Path.Combine(settings.GamePath, "_forever_", "Interface", "AddOns");
            try
            {
                var (docks, roads, doors) = EllesmereTravel.Read(addOns, tree, places.Catalog ?? []);
                places = places with
                {
                    Docks = docks.Count > 0 ? docks : places.Docks,
                    Entrances = EllesmereTravel.Merge(doors, places.Entrances),
                };
                exits = roads;
            }
            catch (Exception e) when (e is IOException or FormatException or OverflowException)
            {
                Settings.LogError(e);
            }
            folder = GameData.FolderFor(index.Build);
            gamePictures = new GamePictures(settings.GamePath, System.IO.Path.Combine(folder, "pictures"),
                System.IO.Path.Combine(folder, "atlases.txt"));
            gamePictures.Loaded += () => Dispatcher.BeginInvoke(() =>
            {
                ShowArrowPicture();
                DrawPins();
                UpdateMinimap();
                DrawDungeon();
            });
            art = new QuestieArt(System.IO.Path.Combine(settings.GamePath, "_forever_", "Interface", "AddOns", "Questie", "Icons"),
                gamePictures.Get);
            ShowArrowPicture();
            Status.Text = "";
            // Azeroth until the game says where you are, so there's a map to browse meanwhile.
            if (index.Maps.FirstOrDefault(m => m.Type == 1) is { } world)
            {
                worldMap = world.Id;
                ShowMap(world.Id);
            }
            if (render is { } r)
            {
                await LoadOpenMap(addOns);
                await Render(r);
                return;
            }
            _ = LoadOpenMap(addOns);
        }
        catch (Exception e) // the app's one boundary: anything here means no maps, so say why on screen
        {
            problem = "Couldn't read the map data: " + e.Message + " Check GamePath in " +
                System.IO.Path.Combine(Settings.Folder, "settings.json") + ".";
            ShowStatus();
            return;
        }

        // The strip sits in the top left corner of the game's screen: the primary monitor's corner.
        var game = Monitors.All().First(m => m.Primary);
        watcher.Updated += result => Dispatcher.BeginInvoke(() => Show(result));
        watcher.Start(game.Left, game.Top);
    }

    void Show((StripState? State, StripError Error, int Version) result)
    {
        if (result.Error == StripError.WrongVersion)
        {
            oldAddon = $"The addon sends strip version {result.Version}; this app reads version {Strip.Version}. Update both.";
            return;
        }
        if (result.Error != StripError.BadChecksum) oldAddon = null; // (an old strip fails its checksum now and then too)
        var state = result.State;
        if (state == null) return; // a frame caught mid-redraw, or the game isn't showing: the clock marks it stale
        lastGood = DateTime.Now;
        playerMap = state.Map;
        playerAt = state.HasPosition ? new Point(state.X, state.Y) : null;

        // Into another zone while following: that zone, as zoomed in as you were, or whole; on you, if it was
        if (following && state.Map != 0 && state.Map != shownMap)
            ShowMap(state.Map, zoom > 1 ? ViewOn(shownMap, state.Map, CurrentView())
                : centered && state.HasPosition ? new Rect(state.X - 0.5, state.Y - 0.5, 1, 1) : null);
        noQuestie = state.Flags.HasFlag(StripFlags.NoQuestie);
        UseOpenMap(!state.Flags.HasFlag(StripFlags.NoOpenMap));
        // Each slot is about one map; what changed is taken in once for the whole update.
        bool icons = false, pictures = false, player = false, explored = false, pins = false, tips = false, inside = false;
        foreach (var slot in state.Slots)
        {
            var change = board.Add(slot);
            if (!change.Pins && !change.Tips) continue;
            if (change.Map == IconChoices) icons = true;
            else if (change.Map == Pictures) pictures = true;
            else if (change.Map == PlayerInfo) player = true;
            else if (change.Map == ExploredInfo) explored = true;
            else if (change.Map == DungeonInfo) inside = true;
            else if (change.Map != 0 && PinMaps().Contains(change.Map))
            {
                if (change.Pins) pins = true;
                else tips = true;
            }
        }
        if (icons) ChooseIcons();
        if (pictures && art?.Townsfolk(board.Tips(Pictures)) == true) pins = true;
        if (player) ReadPlayer();
        if (explored) ReadExplored();
        if (inside) ReadDungeon();
        if (pins) DrawPins();
        if (tips) UpdateHover();

        var parts = new List<string>();
        if (state.HasPosition)
        {
            string where = $"{state.X * 100:0.0}, {state.Y * 100:0.0}";
            parts.Add(state.Map == shownMap ? where : $"You: {tree[state.Map]?.Name ?? "map " + state.Map}  {where}");
        }
        else if (state.Flags.HasFlag(StripFlags.InInstance)) parts.Add("In an instance: the game gives no position here");
        else parts.Add("No position here");
        if (state.Flags.HasFlag(StripFlags.InCombat)) parts.Add("in combat");
        if (state.Flags.HasFlag(StripFlags.Dead)) parts.Add("dead");
        Detail.Text = string.Join("  ·  ", parts);

        // Your arrow shows on your map and on the maps that hold it: your zone's continent, and Azeroth. With
        // OpenMap's art, also on a neighbouring zone's, past its edge.
        var at = state.HasPosition && MapImage.Source != null ? OnShown(state.Map, state.X, state.Y) : null;
        Arrow.Visibility = at != null ? Visibility.Visible : Visibility.Collapsed;
        if (at is not { } spot)
        {
            motion.Reset(); // when it comes back, it appears where you are rather than sliding there
            return;
        }
        var now = time.Elapsed;
        // The game counts facing counterclockwise from north; the screen turns clockwise.
        double angle = state.HasFacing ? -state.FacingRadians * 180 / Math.PI : motion.At(now).Angle;
        motion.MoveTo(spot.X * MapCanvas.Width, spot.Y * MapCanvas.Height, angle, state.Counter, now, MapCanvas.Width * Jump);
        if (!motion.Moving(now)) DrawArrow(now); // a jump, at once; a glide only in frames, or a refresh shows two steps
        Animate();
    }

    // Draws frames until the arrow, and the map following it, are where they're going.
    void Animate()
    {
        if (animating) return;
        animating = true;
        lastFrame = TimeSpan.Zero;
        FramesFrom();
    }

    // Every frame the window draws while the arrow glides, or the map glides over to you; stops once both are there.
    void OnFrame(TimeSpan now)
    {
        double seconds = lastFrame == TimeSpan.Zero ? 1 / 60.0 : (now - lastFrame).TotalSeconds;
        lastFrame = now;
        if (!DrawArrow(now, seconds) || motion.Moving(now)) return;
        animating = false;
        FramesFrom();
    }

    // A frame, drawn for the time given: moves whatever glides.
    void Frame(TimeSpan now)
    {
        if (animating) OnFrame(now);
        if (gliding) Glide(now);
    }

    // Frames come once a refresh of the window's monitor, each drawn for its refresh's time, so each refresh shows a
    // glide an even step on. WPF raises its own frames at the main monitor's rate (240 a second here) whatever monitor
    // the window is on, and a slower monitor throws most of them away; they're used only where Windows can't tell the
    // refreshes. (Waiting on WPF's frames for the refreshes doesn't work: raised for nothing, they come unevenly.)
    void FramesFrom()
    {
        bool wpf = (animating || gliding) && refreshes == null;
        if (wpf == wpfFrames) return;
        wpfFrames = wpf;
        if (wpf) CompositionTarget.Rendering += OnWpfFrame;
        else CompositionTarget.Rendering -= OnWpfFrame;
    }

    // On the refreshes' thread: a frame right after each while something glides, one waiting at most.
    void OnRefresh(Refreshes from)
    {
        if ((animating || gliding) && Interlocked.Exchange(ref frameWaiting, 1) == 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                frameWaiting = 0;
                if (refreshes == from) Frame(from.At);
            });
    }

    // On the refreshes' thread: they can't be told any more (the monitor went), so WPF's frames until they can.
    void OnRefreshesFailed(Refreshes from) => Dispatcher.BeginInvoke(() =>
    {
        if (refreshes != from) return;
        refreshes = null;
        FramesFrom();
    });

    void OnWpfFrame(object? sender, EventArgs e)
    {
        var frame = ((RenderingEventArgs)e).RenderingTime;
        if (frame == wpfFrame) return; // (raised more than once a frame at times)
        wpfFrame = frame;
        // Drawn for the frame's own time rather than when this runs, which varies by a millisecond or two and shook
        // the map. The two clocks run together, so the least gap seen between them turns one into the other.
        var gap = time.Elapsed - frame;
        frameClock = frameClock is { } c && c + FrameCreep < gap ? c + FrameCreep : gap;
        Frame(frame + frameClock.Value);
    }

    // Tells the refreshes of the monitor the window is on, afresh when it moves to another.
    void WatchRefreshes()
    {
        var device = Monitors.Of(new WindowInteropHelper(this).Handle);
        if (refreshes?.Device == device) return;
        refreshes?.Dispose();
        refreshes = Refreshes.Open(device, time, OnRefresh, OnRefreshesFailed);
        FramesFrom();
    }

    // The monitors changed (one added or taken away, a new size or rate): their refreshes are told afresh.
    IntPtr OnMessage(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message != 0x007E) return IntPtr.Zero; // WM_DISPLAYCHANGE
        refreshes?.Dispose();
        refreshes = null;
        WatchRefreshes();
        return IntPtr.Zero;
    }

    // Places the arrow where it is at the time given. Following you, the map moves to keep you in the middle, at any
    // zoom, like a big minimap: with you as you move, and gliding over when you're off the middle (zoomed onto your zone
    // from the continent, Find me, a hearthstone). Where the map can't go that far past its edges, as near as it goes.
    // False while it glides.
    bool DrawArrow(TimeSpan now, double seconds = 0)
    {
        var (x, y, angle) = motion.At(now);
        ArrowAt.X = x;
        ArrowAt.Y = y;
        ArrowTurn.Angle = angle;
        if (!following || !centered || !motion.Placed || Arrow.Visibility != Visibility.Visible)
        {
            catchingUp = false;
            return true;
        }
        var off = Clamped(new Vector(MapCanvas.Width / 2 - x * zoom, MapCanvas.Height / 2 - y * zoom)) - pan;
        if (off.Length > MapCanvas.Width / 100) catchingUp = true; // over a hundredth of the window: glides
        if (catchingUp && off.Length > 0.25)
        {
            pan += off * (1 - Math.Exp(-seconds / CatchUp));
            ApplyZoom();
            return false;
        }
        catchingUp = false;
        if (off.Length > 0)
        {
            pan += off;
            ApplyZoom();
        }
        return true;
    }

    // Blizzard's own map arrow (the art its map draws you with, as OpenMap does), once read from the game's files; the
    // drawn arrow until then, or if the game hasn't it.
    void ShowArrowPicture()
    {
        if (ArrowPicture.Source != null || art?.Picture("a:ui-worldmaparrow-2x", Colors.White) is not { } picture) return;
        ArrowPicture.Source = picture;
        ArrowPicture.Visibility = Visibility.Visible;
        ArrowDrawn.Visibility = Visibility.Collapsed;
    }

    // OpenMap's Find me (middle-click, Back to me, or the mouse off the window a while after looking elsewhere): back
    // to you at about this zoom, kept in the middle as you move.
    void FindMe()
    {
        following = true;
        centered = true;
        if (playerMap != 0 && tree[playerMap] != null && shownMap != playerMap)
        {
            double across = ViewOn(shownMap, playerMap, CurrentView())?.Width ?? 1;
            var (x, y) = playerAt is { } at ? (at.X, at.Y) : (0.5, 0.5);
            ShowMap(playerMap, new Rect(x - across / 2, y - across / 2, across, across));
        }
        ShowBackToMe();
        DrawArrow(time.Elapsed); // (on this map, it glides over to you)
        Animate();
    }

    // Back to me shows whenever the map isn't following you in the middle: browsing elsewhere, or after a drag.
    void ShowBackToMe() => BackToMe.Visibility = following && centered ? Visibility.Collapsed : Visibility.Visible;

    // The part of the shown map on screen (0 to 1).
    Rect CurrentView() => new(-pan.X / zoom / MapCanvas.Width, -pan.Y / zoom / MapCanvas.Height, 1 / zoom, 1 / zoom);

    // After a drag on a zone: when the middle of the view is on a neighbour's land now, that zone becomes the map, at
    // the same view, as OpenMap loads the zone in view.
    void TakeZoneInView()
    {
        if (!PastEdges || tree[shownMap] is not { } shown || tree[shown.Parent] is not { } continent) return;
        var view = CurrentView();
        if (ViewOn(shown.Id, continent.Id, view) is not { } onContinent) return;
        var to = tree.Holder(continent.Id, onContinent.X + onContinent.Width / 2, onContinent.Y + onContinent.Height / 2,
            onContinent.Width, Land);
        if (to is not { Type: 3 } || to.Id == shown.Id || ViewOn(shown.Id, to.Id, view) is not { } there) return;
        following = to.Id == playerMap;
        ShowMap(to.Id, there);
    }

    // Your level and Fishing rank, from the addon: "level 23", "fishing 150"; "unexplored 1" with /sidemap unexplored;
    // "doors 1" and "travel 1" while a HandyNotes plugin on in game shows dungeon doors, or boats, zeppelins and the like.
    void ReadPlayer()
    {
        var tips = board.Tips(PlayerInfo);
        bool unexplored = false, doors = false, travel = false;
        foreach (var text in tips)
            if (text?.Split(' ') is [var what, var number] && int.TryParse(number, out int value))
            {
                if (what == "level") playerLevel = value;
                else if (what == "fishing") fishingRank = value;
                else if (what == "unexplored") unexplored = value == 1;
                else if (what == "doors") doors = value == 1;
                else if (what == "travel") travel = value == 1;
            }
        if (!tips.Contains(null) && unexplored != showUnexplored) // (only once all are in: one missing isn't "off")
        {
            showUnexplored = unexplored;
            RedrawArt();
        }
        if (!tips.Contains(null) && (doors, travel) != (pluginDoors, pluginTravel))
        {
            (pluginDoors, pluginTravel) = (doors, travel);
            DrawPins();
        }
        UpdatePointer();
    }

    // The pieces of each zone's map you've explored, from the addon: "<map> w.h.x.y ..." in base 36, a zone perhaps over
    // several tips. Fog goes on the rest.
    void ReadExplored()
    {
        if (OpenMapArt.ReadExplored(board.Tips(ExploredInfo)) is not { } read) return; // not all in: the old fog stays
        explored = read;
        RedrawArt();
        ShowFog();
    }

    // OpenMap on or off in game: its map, or the game's own, redrawn at the same view. Its levels and fishing on hover
    // go with it, as the game's map shows neither.
    void UseOpenMap(bool on)
    {
        if (openMapOff == !on) return;
        openMapOff = !on;
        openMap = on ? openMapCopy : null;
        exploredPictures.Clear();
        if (tree[shownMap] != null) ShowMap(shownMap, CurrentView());
        ShowFog();
        UpdateMinimap();
    }

    // The shown map's own picture again, after what it's drawn from changed.
    void RedrawArt()
    {
        exploredPictures.Clear();
        if (tree[shownMap] is { } entry) MapImage.Source = MapPicture(entry);
    }

    // A map's own picture. Without OpenMap, a zone as the game's map draws it: only the land you've explored, the rest
    // bare (or shaded, with /sidemap unexplored). (Alterac Valley's overlays show whole: the addon tells zones only.)
    BitmapSource MapPicture(MapEntry entry)
    {
        if (!GameMap || entry.Bare == null || entry.Type != 3) return Picture(entry.Art);
        if (!exploredPictures.TryGetValue(entry.Id, out var image))
        {
            var (bgra, w, h) = GameData.Explored(folder, entry, explored.GetValueOrDefault(entry.Id),
                showUnexplored ? UnexploredShade : null);
            image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
            image.Freeze();
            exploredPictures[entry.Id] = image;
        }
        return image;
    }

    // Browsing: shows another map. Back on your own map, it follows you again, in the middle.
    void Open(int id)
    {
        following = id == playerMap;
        if (following) centered = true;
        ShowMap(id);
    }

    // Shows a map whole, or at a view on it (0 to 1): the same part of the world a zoom was showing on another map.
    void ShowMap(int id, Rect? view = null)
    {
        if (view == null) zoomLeft = 0; // a map opened whole stops the wheel's glide; a handover carries it on
        shownMap = id;
        motion.Reset(); // a new map: place the arrow, don't slide it from where it was on the old one
        zoom = 1;
        pan = default;
        hovered = null;
        ShowBackToMe();
        ShowCrumbs();
        if (tree[id] is not { } entry)
        {
            MapImage.Source = null;
            ZoneName.Text = $"Map {id}";
            ShowOpenMap(null);
            DrawPins();
            return;
        }
        ZoneName.Text = entry.Name;
        MapCanvas.Width = MapImage.Width = entry.Width;
        MapCanvas.Height = MapImage.Height = entry.Height;
        MapImage.Source = MapPicture(entry);
        ShowOpenMap(entry);
        if (view is { } v)
        {
            double w = entry.Width, h = entry.Height;
            zoom = Math.Clamp(1 / v.Width, LeastZoom(), MaxZoomAt(v.X + v.Width / 2, v.Y + v.Height / 2));
            pan = new Vector(w / 2 - (v.X + v.Width / 2) * w * zoom, h / 2 - (v.Y + v.Height / 2) * h * zoom);
        }
        ApplyZoom();
        DrawHighlight();
        DrawPins();
    }

    // Copies OpenMap's art the first time (or after OpenMap changes it), then draws it on the shown map.
    async Task LoadOpenMap(string addOns)
    {
        try
        {
            var progress = new Progress<string>(text =>
            {
                busy = text + "…";
                ShowStatus();
            });
            string maps = folder;
            try
            {
                openMapSettings = OpenMapSettings.Read(settings.GamePath);
            }
            catch (Exception e) when (e is IOException or InvalidDataException) // OpenMap's defaults
            {
                Settings.LogError(e);
            }
            var art = await PictureThread.Run(() => OpenMapArt.Open(addOns, maps, progress));
            if (art == null)
            {
                openMapMissing = true;
                RedrawArt();
                return;
            }
            art.Desaturation = openMapSettings.Desaturate; // (the tiles are baked with all their colour)
            try
            {
                ground = await MakeGround(art);
            }
            catch (Exception e) // no ground: the maps' own art under the tiles
            {
                Settings.LogError(e);
            }
            openMapCopy = art;
            openMap = openMapOff ? null : art;
            close = MakeClose(art);
            stitch = new StitchView(TileLayer, art);
            if (tree[shownMap] is { } entry) ShowOpenMap(entry);
            ApplyZoom();
            DrawPins();
        }
        catch (Exception e) // no OpenMap art: the maps' own, as before
        {
            Settings.LogError(e);
        }
        finally
        {
            busy = null;
            ShowStatus();
        }
    }

    // OpenMap's map on the shown map, where it covers it: Azeroth, a continent, or a zone on one. The ground under its
    // tiles as OpenMap draws it (the map's own art hidden), the tiles, and the cities' own maps over them.
    void ShowOpenMap(MapEntry? entry)
    {
        stitch?.Clear();
        CityTopLayer.Children.Clear();
        BannerLayer.Children.Clear();
        cityTops.Clear();
        cityBanners.Clear();
        stitchBox = entry != null ? StitchBox(entry.Id) : null;
        bool grounded = ground != null && stitchBox != null && tree[worldMap] != null;
        GroundLayer.Visibility = NameLayer.Visibility = grounded ? Visibility.Visible : Visibility.Collapsed;
        MinimapLayer.Visibility = CaveLayer.Visibility = stitchBox != null ? Visibility.Visible : Visibility.Collapsed;
        MapImage.Opacity = grounded ? 0 : 1;
        if (entry == null || stitchBox is not { } box) return;
        double w = MapCanvas.Width, h = MapCanvas.Height;
        if (tree[worldMap] is { } world)
        {
            // world units (Azeroth's art px) to the shown map's
            double sx = w / ((box.Right - box.Left) * world.Width), sy = h / ((box.Bottom - box.Top) * world.Height);
            GroundLayer.RenderTransform = NameLayer.RenderTransform = MinimapLayer.RenderTransform = CaveLayer.RenderTransform =
                new MatrixTransform(sx, 0, 0, sy, -box.Left * world.Width * sx, -box.Top * world.Height * sy);
        }
        // The cities are the maps on a continent with no land outline of their own. Each goes over the tiles, cut to
        // the city, fading in as the view closes on it; on the city's own map too, as OpenMap: zooming in onto it
        // changes nothing but the title.
        var widths = new Dictionary<int, double>();
        var cities = tree.Children(worldMap).Where(c => c.Type == 2).SelectMany(c => tree.Children(c.Id))
            .Where(m => m.Type == 3 && m.Mask == null && m.Rect != null);
        foreach (var city in cities)
        {
            if (tree.Convert(city.Id, entry.Id, 0, 0) is not { } a || tree.Convert(city.Id, entry.Id, 1, 1) is not { } b
                || b.X < -Reach || a.X > 1 + Reach || b.Y < -Reach || a.Y > 1 + Reach)
                continue;
            var top = new Image
            {
                Source = Picture(city.Art), Stretch = Stretch.Fill, OpacityMask = CityCut(city.Id),
                Width = (b.X - a.X) * w, Height = (b.Y - a.Y) * h,
            };
            Canvas.SetLeft(top, a.X * w);
            Canvas.SetTop(top, a.Y * h);
            CityTopLayer.Children.Add(top);
            cityTops.Add((city.Id, b.X - a.X, top));
            widths[city.Id] = b.X - a.X;
        }
        // The cities' name banners, on their zones' art (not on the city's own map: that has its name)
        foreach (var banner in openMap!.Banners)
        {
            if (banner.City == entry.Id || tree[banner.Zone] is not { } zone) continue;
            if (tree.Convert(zone.Id, entry.Id, (double)banner.X / zone.Width, (double)banner.Y / zone.Height) is not { } a
                || tree.Convert(zone.Id, entry.Id, (double)(banner.X + banner.W) / zone.Width,
                    (double)(banner.Y + banner.H) / zone.Height) is not { } b
                || b.X < -Reach || a.X > 1 + Reach || b.Y < -Reach || a.Y > 1 + Reach)
                continue;
            try
            {
                var (bgra, pw, ph) = openMap.BannerPicture(banner.City);
                var image = new Image
                {
                    Source = BitmapSource.Create(pw, ph, 96, 96, PixelFormats.Bgra32, null, bgra, pw * 4),
                    Stretch = Stretch.Fill, Width = (b.X - a.X) * w, Height = (b.Y - a.Y) * h,
                };
                Canvas.SetLeft(image, a.X * w);
                Canvas.SetTop(image, a.Y * h);
                BannerLayer.Children.Add(image);
                // (it gives way to the city only when the city's outline keeps its own name: OpenMap's MapCityTitles,
                // the four with outlines. Darnassus's stays: the patch under it would show)
                cityBanners.Add((widths.GetValueOrDefault(banner.City), image, openMap.CityMasks.Contains(banner.City)));
            }
            catch (Exception e) when (e is IOException or InvalidDataException) // a banner that won't read: left off
            {
                Settings.LogError(e);
            }
        }
        FadeCities();
        ShowFog();
    }

    // The ground's pictures from OpenMap's copy (off the UI thread), laid on the ground layer.
    async Task<OpenMapGround?> MakeGround(OpenMapArt art)
    {
        if (tree[worldMap] is not { } world) return null;
        var continents = new List<OpenMapGround.Continent>();
        foreach (var c in tree.Children(worldMap).Where(c => c.Type == 2))
            if (tree.Lift(c.Id, worldMap, 0, 0) is { } a && tree.Lift(c.Id, worldMap, 1, 1) is { } b)
                continents.Add(new OpenMapGround.Continent(c.Id, new Rect(new Point(a.X, a.Y), new Point(b.X, b.Y)), c.Width, c.Height));
        string maps = folder;
        Raster? GameArt(int id) =>
            tree[id] is { } map && File.Exists(System.IO.Path.Combine(maps, map.Art))
                ? Raster.Of(OpenMapArt.Read(System.IO.Path.Combine(maps, map.Art)))
                : null;
        var s = openMapSettings;
        string gamePath = settings.GamePath;
        var names = tree.Children(worldMap).ToDictionary(c => c.Id, c => c.Name);
        // (the sea chart is laid out for the view's shape: every map's, the world map's 3:2)
        var pictures = await PictureThread.Run(() => OpenMapGround.Prepare(art, s, world.Width, world.Height, continents, GameArt,
            (double)world.Width / world.Height, NameFont(gamePath, maps), id => names.GetValueOrDefault(id)));
        return OpenMapGround.Build(GroundLayer, NameLayer, pictures);
    }

    // The game's font for the names OpenMap letters (Friz Quadrata), read from the game's files once and kept with the
    // maps; null when the game has none.
    static string? NameFont(string gamePath, string maps)
    {
        string path = System.IO.Path.Combine(maps, "FRIZQT__.TTF");
        if (File.Exists(path)) return path;
        try
        {
            if (GameData.GameFile(GameData.OpenBuild(gamePath), @"Fonts\FRIZQT__.TTF") is not { } font) return null;
            File.WriteAllBytes(path + ".part", font);
            File.Move(path + ".part", path, overwrite: true);
            return path;
        }
        catch (Exception e) // no names, the rest of the ground as it is
        {
            Settings.LogError(e);
            return null;
        }
    }

    // OpenMap's zoom (1: the whole world in view) for the shown view: the world map's shape, so the share of its width
    // in view, turned over.
    double WorldZoom() => stitchBox is { } box ? zoom / (box.Right - box.Left) : 1;

    // The maps whose pins show: the shown map and those it holds; with OpenMap's art on a zone, also its neighbours'
    // (not the continent's own: those are the zones' again).
    List<int> PinMaps()
    {
        var maps = tree.Inside(shownMap).ToList();
        if (PastEdges && tree[shownMap] is { } shown)
            maps.AddRange(tree.Inside(shown.Parent).Where(m => tree[m]?.Type >= 3 && !maps.Contains(m)));
        return maps;
    }

    // What's under the mouse, in the header: the zone or city, its levels in the game's colors for your level, the
    // spot's coordinates on it, and, once the game says you fish, the skill where every cast there lands.
    void UpdatePointer()
    {
        Pointer.Inlines.Clear();
        if (mouse is not { } at || PlaceAt(at.X / MapCanvas.Width, at.Y / MapCanvas.Height) is not { } place) return;
        var (map, x, y) = place;
        Pointer.Inlines.Add(new Run(map.Name) { Foreground = Gold });
        if (Levels(map.Id) is { } levels) Pointer.Inlines.Add(new Run("  " + levels.Text) { Foreground = levels.Color });
        Pointer.Inlines.Add(new Run($"  {x * 100:0.0}, {y * 100:0.0}"));
        if (fishingRank is int rank && openMap?.Fishing.TryGetValue(map.Id, out int fishBase) == true)
        {
            Pointer.Inlines.Add(new LineBreak());
            var color = rank >= fishBase + 95 ? FishGreen : rank >= fishBase + 45 ? Yellow : FishRed;
            Pointer.Inlines.Add(new Run($"Fishing {Math.Max(1, fishBase + 95)}") { Foreground = color });
        }
    }

    // The zone or city under a point of the shown map (0 to 1), and the point on it: the smallest map with land there.
    // Null over the sea, or on a map no zone is on.
    (MapEntry Map, double X, double Y)? PlaceAt(double x, double y)
    {
        if (tree[shownMap] is not { } shown) return null;
        var map = shown is { Type: 3, Rect: not null } && tree[shown.Parent] is { Type: 2 } continent ? continent : shown;
        if (tree.Convert(shown.Id, map.Id, x, y) is not { } at) return null;
        for (int steps = 0; steps < 4 && tree.Holder(map.Id, at.X, at.Y, 0, Land) is { Rect: { } rect } child; steps++)
        {
            at = MapTree.Into(rect, at.X, at.Y);
            map = child;
        }
        return map.Type == 3 ? (map, at.X, at.Y) : null;
    }

    // A zone's level range as "(1-10)" (or "(60)") in its color for you; null for a map with none (cities, continents).
    (string Text, Brush Color)? Levels(int map) =>
        openMap?.ZoneLevels.GetValueOrDefault(map) is [int lo, int hi] ? (lo == hi ? $"({lo})" : $"({lo}-{hi})", LevelBrush(lo, hi)) : null;

    // A zone's levels in the game's quest colors for you, as OpenMap colors them: red or orange above you, yellow
    // while you're in it, green below, gray far below. Dim until the addon says your level.
    Brush LevelBrush(int lo, int hi)
    {
        if (playerLevel is not int me) return Dim;
        if (me >= lo && me <= hi) return Yellow;
        int quest = me < lo ? lo : hi - 2, diff = quest - me;
        if (diff >= 5) return Red;
        if (diff >= 3) return Orange;
        if (diff >= -2) return Yellow;
        int gray = me <= 5 ? 0 : me <= 39 ? me - 5 - me / 10 : me <= 59 ? me - 1 - me / 5 : me - 9; // the game's trivial level
        return quest > gray ? Green : Gray;
    }

    // OpenMap's fog over each zone's unexplored pieces, as its "dim" draws it: for the zones the addon has said what
    // you've explored, matched by where each piece sits on the zone's art.
    void ShowFog()
    {
        FogLayer.Children.Clear();
        // (only with OpenMap's unexplored areas set to "dim": "show" leaves them as they are, and "hide" isn't drawn)
        if (openMap == null || stitchBox == null || openMapSettings.Unexplored != "dim" || tree[shownMap] is not { } entry) return;
        double w = MapCanvas.Width, h = MapCanvas.Height;
        foreach (var (zoneId, pieces) in openMap.Fog)
        {
            if (!explored.TryGetValue(zoneId, out var seen) || tree[zoneId] is not { } zone) continue;
            if (tree.Convert(zoneId, entry.Id, 0, 0) is not { } a || tree.Convert(zoneId, entry.Id, 1, 1) is not { } b
                || b.X < -Reach || a.X > 1 + Reach || b.Y < -Reach || a.Y > 1 + Reach)
                continue;
            double sx = (b.X - a.X) * w / zone.Width, sy = (b.Y - a.Y) * h / zone.Height; // canvas units per art px
            foreach (var piece in pieces)
            {
                if (piece.Key.Split(':').Select(int.Parse).ToArray() is not [int pw, int ph, int px, int py]
                    || seen.Contains((px, py)))
                    continue;
                if (!fogPictures.TryGetValue((zoneId, piece.N), out var picture))
                {
                    try
                    {
                        picture = fogPictures[(zoneId, piece.N)] = openMap.FogPicture(zoneId, piece, FogColor);
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException) // a piece that won't read: no fog there
                    {
                        Settings.LogError(e);
                        continue;
                    }
                }
                var image = new Image { Source = picture, Stretch = Stretch.Fill, Width = pw * sx, Height = ph * sy };
                Canvas.SetLeft(image, a.X * w + px * sx);
                Canvas.SetTop(image, a.Y * h + py * sy);
                FogLayer.Children.Add(image);
            }
        }
    }

    // OpenMap's minimap over its art for the view (Close.lua's S.SetView): its strength from your settings by the zoom,
    // and by how much the view's middle is in a city's own map; and the caves of the continent under the middle, the
    // world above going out of focus as one surfaces.
    void UpdateMinimap()
    {
        if (close == null || stitchBox is not { } box) return;
        var view = CurrentView();
        double bw = box.Right - box.Left, bh = box.Bottom - box.Top;
        var onWorld = new Rect(box.Left + view.X * bw, box.Top + view.Y * bh, view.Width * bw, view.Height * bh);
        double u = onWorld.X + onWorld.Width / 2, v = onWorld.Y + onWorld.Height / 2;
        int? world = tree.Holder(worldMap, u, v, 0, Land) is { Type: 2 } c && worlds.TryGetValue(c.Id, out var yards) ? yards.MapId : null;
        double under = close.SetView(onWorld, WorldZoom(), CityCover(u, v, true), CityCover(u, v, false), world);
        ground?.SetUnderground(under);
    }

    // The minimap's detail, as OpenMap draws it: over the zones' art, and with the ground, in the gaps between them.
    OpenMapClose? MakeClose(OpenMapArt art)
    {
        if (gamePictures is not { } pictures || tree[worldMap] is not { } world) return null;
        var continents = new List<OpenMapClose.Continent>();
        foreach (var c in tree.Children(worldMap).Where(c => c.Type == 2))
            if (worlds.TryGetValue(c.Id, out var yards) && tree.Lift(c.Id, worldMap, 0, 0) is { } a && tree.Lift(c.Id, worldMap, 1, 1) is { } b)
                continents.Add(new(c.Id, yards.MapId,
                    new Rect(new Point(a.X * world.Width, a.Y * world.Height), new Point(b.X * world.Width, b.Y * world.Height)), yards));
        Raster? Tile(int file)
        {
            if (pictures.Get("f:" + file) is not { } p) return null; // (asked for: drawn when it comes in)
            pictures.Forget("f:" + file); // (the minimap keeps its own copy, softened and tinted)
            return Raster.Of(p);
        }
        return new OpenMapClose(art, openMapSettings, world.Width, world.Height, continents, Tile, ZoneAt, MinimapLayer,
            ground?.GapMinimap ?? new Canvas(), CaveLayer, UndergroundCity);

        // an underground city's box in world units, and how far its own map has come in, while it's drawn
        (Rect, double)? UndergroundCity(int id) =>
            cityTops.FirstOrDefault(c => c.Id == id).City is { } image && tree.Lift(id, worldMap, 0, 0) is { } a
            && tree.Lift(id, worldMap, 1, 1) is { } b
                ? (new Rect(new Point(a.X * world.Width, a.Y * world.Height), new Point(b.X * world.Width, b.Y * world.Height)), image.Opacity)
                : null;
    }

    // How much the cities' own maps cover a point on the world (Stitch.lua's Cover): full in the middle, easing off
    // toward the edge of each one's box, as far as it's faded in. Underground: Ironforge and the Undercity (their
    // minimap is the surface over them); else the others.
    double CityCover(double u, double v, bool underground)
    {
        double cover = 0;
        foreach (var (id, _, city) in cityTops)
        {
            if ((id is 1455 or 1458) != underground || tree.Lift(id, worldMap, 0, 0) is not { } a
                || tree.Lift(id, worldMap, 1, 1) is not { } b || u <= a.X || u >= b.X || v <= a.Y || v >= b.Y)
                continue;
            double e = Math.Min(Math.Min(u - a.X, b.X - u) / (b.X - a.X), Math.Min(v - a.Y, b.Y - v) / (b.Y - a.Y)) * 2;
            cover = Math.Max(cover, city.Opacity * Math.Min(1, e * 2.5));
        }
        return cover;
    }

    // The deepest zone or city at a point on the world (0 to 1), as OpenMap's ChainAt finds it: a city only in the
    // middle of its box (a quarter of each side is left to its zone).
    int? ZoneAt(double u, double v)
    {
        int map = worldMap;
        double x = u, y = v;
        int? deepest = null;
        for (int steps = 0; steps < 4 && tree.Holder(map, x, y, 0, Land) is { Rect: { } rect } child; steps++)
        {
            var (cx, cy) = MapTree.Into(rect, x, y);
            if (child is { Type: 3, Mask: null } && (Math.Min(cx, 1 - cx) < 0.25 || Math.Min(cy, 1 - cy) < 0.25))
                return tree.Holder(map, x, y, 0, Land, c => c.Mask != null)?.Id ?? deepest; // (near a city's edge: its zone)
            (map, x, y, deepest) = (child.Id, cx, cy, child.Id);
        }
        return deepest;
    }

    // A city's own map comes in over the tiles as the view closes on it, as OpenMap's does (CITY_FADE): from none while
    // it fills a fifth of the view's width to all of it at two fifths; Orgrimmar and Thunder Bluff from a twelfth to a
    // quarter, their zones painting them as no more than a blur (CITY_FADE_OF). The zones' banners for them come and go
    // with the zones' detail, and give way to a city that keeps its own name from a quarter to two fifths (BANNER_OUT).
    void FadeCities()
    {
        static double Smooth(double from, double to, double x)
        {
            double t = Math.Clamp((x - from) / (to - from), 0, 1);
            return t * t * (3 - 2 * t);
        }
        foreach (var (id, width, city) in cityTops)
        {
            var (from, to) = id is 1454 or 1456 ? (0.08, 0.25) : (0.2, 0.4);
            double shown = Smooth(from, to, width * zoom);
            city.Opacity = shown;
            city.Visibility = shown > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        double detail = ground?.Detail ?? 1;
        foreach (var (width, banner, givesWay) in cityBanners)
        {
            double gone = givesWay ? Smooth(0.25, 0.4, width * zoom) : 0;
            banner.Opacity = Math.Round(detail * (1 - gone) * 50) / 50;
        }
    }

    // OpenMap's outline for a city's own map (its plan and its name), or a round fade for a city it has none for.
    Brush CityCut(int city)
    {
        if (cityCuts.TryGetValue(city, out var cut)) return cut;
        cut = RoundFade;
        if (openMap?.CityMasks.Contains(city) == true)
        {
            try
            {
                var (bgra, w, h) = openMap.CityMask(city);
                // Faded out over the map's outer few percent, where its torn paper frame is: Orgrimmar's outline runs
                // down to the edge at its gate, and the frame showed there as a hard line.
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        double edge = Math.Min(Math.Min(x + 0.5, w - x - 0.5) / w, Math.Min(y + 0.5, h - y - 0.5) / h);
                        double t = Math.Clamp((edge - 0.025) / 0.035, 0, 1);
                        int i = (y * w + x) * 4 + 3;
                        bgra[i] = (byte)(bgra[i] * t * t * (3 - 2 * t));
                    }
                var brush = new ImageBrush(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4));
                brush.Freeze();
                cut = brush;
            }
            catch (Exception e) when (e is IOException or InvalidDataException) // the round fade instead
            {
                Settings.LogError(e);
            }
        }
        return cityCuts[city] = cut;
    }

    // The map's box on Azeroth's map, when OpenMap's art goes on it: Azeroth, a continent, or a zone on one.
    MapRect? StitchBox(int id) =>
        openMap != null && tree[id] is { Type: >= 1 and <= 3 }
        && tree.Lift(id, worldMap, 0, 0) is { } a && tree.Lift(id, worldMap, 1, 1) is { } b
            ? new MapRect(a.X, a.Y, b.X, b.Y)
            : null;

    // A zone (or city) on a continent, with OpenMap's art: it pans past its edges into its neighbours.
    bool PastEdges => stitchBox != null && tree[shownMap] is { Type: 3, Rect: not null } map && tree[map.Parent] is { Type: 2 };

    // The tiles for the part of the map on screen, at the detail the window needs.
    void UpdateTiles()
    {
        if (stitch == null || stitchBox is not { } box || tree[worldMap] is not { } world || MapBox.ActualWidth <= 0) return;
        double w = MapCanvas.Width, h = MapCanvas.Height, bw = box.Right - box.Left, bh = box.Bottom - box.Top;
        double x0 = -pan.X / zoom, y0 = -pan.Y / zoom; // the canvas on screen, from its top left
        var onScreen = new Rect(box.Left + x0 / w * bw, box.Top + y0 / h * bh, bw / zoom, bh / zoom);
        double screen = MapBox.ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX;
        stitch.Show(onScreen, screen, new Rect(box.Left, box.Top, bw, bh), new Size(w, h), world.Width, world.Height);
    }

    // A point on another map, as it shows on the shown one: on a map it holds, or with OpenMap's art, on a neighbour
    // close enough to pan to.
    (double X, double Y)? OnShown(int map, double x, double y)
    {
        if (tree.Lift(map, shownMap, x, y) is { } at) return at;
        if (!PastEdges || tree.Convert(map, shownMap, x, y) is not { } near) return null;
        return near.X >= -Reach && near.X <= 1 + Reach && near.Y >= -Reach && near.Y <= 1 + Reach ? near : null;
    }

    // A round fade for a city's map in its hole, as OpenMap draws them: solid to half way out, gone at the edge.
    static Brush MakeRoundFade()
    {
        var brush = new RadialGradientBrush(
        [
            new GradientStop(Color.FromArgb(255, 0, 0, 0), 0.55),
            new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.98),
        ]);
        brush.Freeze();
        return brush;
    }

    // The way down to the shown map, each step a button; a step with maps under it gets a list of them.
    void ShowCrumbs()
    {
        Crumbs.Children.Clear();
        var trail = tree.Trail(shownMap);
        foreach (var map in trail)
        {
            if (Crumbs.Children.Count > 0)
                Crumbs.Children.Add(new TextBlock { Text = "›", Foreground = Dim, Margin = new Thickness(2, 1, 2, 0) });
            var step = new Button { Content = map.Name, Style = (Style)FindResource("Flat") };
            if (map.Id == shownMap) step.Foreground = Gold;
            int id = map.Id;
            step.Click += (_, _) => Open(id);
            Crumbs.Children.Add(step);

            var under = tree.Children(map.Id).ToList();
            if (under.Count == 0) continue;
            var list = new Button { Content = "▾", Style = (Style)FindResource("Flat"), Foreground = Dim };
            var menu = new ContextMenu { Style = (Style)FindResource("DarkMenu"), PlacementTarget = list };
            foreach (var child in under)
            {
                var item = new MenuItem { Header = child.Name, Style = (Style)FindResource("DarkItem") };
                int childId = child.Id;
                item.Click += (_, _) => Open(childId);
                menu.Items.Add(item);
            }
            list.Click += (_, _) => menu.IsOpen = true;
            Crumbs.Children.Add(list);
        }
    }

    // The wheel turned: zooms that many notches (in when more than 0) around a point on the map box, gliding there.
    void GlideBy(double notches, Point around)
    {
        zoomLeft += Math.Log(ZoomStep) * notches;
        zoomAround = around;
        if (gliding) return;
        gliding = true;
        lastGlide = TimeSpan.Zero;
        FramesFrom();
    }

    // Every frame while the wheel's zoom glides: a share of what's left, so each notch eases in rather than jumps, and
    // notches in a row run on into each other. Stops at the end of the zoom, or once there.
    void Glide(TimeSpan now)
    {
        double seconds = lastGlide == TimeSpan.Zero ? 1 / 60.0 : (now - lastGlide).TotalSeconds;
        lastGlide = now;
        double step = Math.Abs(zoomLeft) < 0.002 ? zoomLeft : zoomLeft * (1 - Math.Exp(-seconds / ZoomGlide));
        zoomLeft -= step;
        if (step != 0 && !ZoomAt(MapBox.TranslatePoint(zoomAround, MapCanvas), Math.Exp(step))) zoomLeft = 0;
        if (zoomLeft != 0) return;
        gliding = false;
        FramesFrom();
        // What's under the mouse now (another map, after a handover)
        if (MapBox.IsMouseOver)
        {
            mouse = Mouse.GetPosition(MapCanvas);
            mouseInTipSpace = Mouse.GetPosition(TipSpace);
        }
        UpdateHover();
        UpdatePointer();
    }

    // Zoom: the wheel zooms in and out around the mouse; dragging moves the zoomed map. Past a map's own level the
    // zoom carries on in the map at the new level, at the same view. False when it can't go further.
    bool ZoomAt(Point at, double factor)
    {
        // Following you in the middle: the zoom is round you, wherever the mouse is.
        if (following && centered && Arrow.Visibility == Visibility.Visible) at = new Point(ArrowAt.X, ArrowAt.Y);
        double w = MapCanvas.Width, h = MapCanvas.Height, wanted = zoom * factor;
        var after = pan + (Vector)at * (zoom - wanted); // the pan that keeps the spot under the mouse where it is
        var view = new Rect(-after.X / wanted / w, -after.Y / wanted / h, 1 / wanted, 1 / wanted);
        if (Handover(view, new Point(at.X / w, at.Y / h), factor > 1)) return true;
        double most = MaxZoomAt(at.X / w, at.Y / h);
        if (factor > 1) most = Math.Max(most, zoom); // (zooming in never takes it out: deep over a cave, the mouse moved off it)
        double next = Math.Clamp(wanted, LeastZoom(), most);
        if (next == zoom) return false;
        pan += (Vector)at * (zoom - next); // keep the spot under the mouse where it is
        zoom = next;
        ApplyZoom(); // (pins and the arrow keep their size on screen as the map grows)
        return true;
    }

    // Zooms in deep enough on a continent to reach every zone, and in a zone to reach its city (Ironforge, on Dun
    // Morogh, takes over 6 times). The art goes soft at the deepest zoom.
    static double MaxZoomOf(MapEntry? map) => map?.Type <= 2 ? 16 : 8;

    // The deepest zoom at a point of the shown map (0 to 1): the map's, and over a cave with OpenMap's caves on, on in
    // till its map fills nine tenths of the view (OpenMap's MaxZoomAt): at most six times the map's, and OpenMap's
    // deepest over a city at its deepest setting, 288 times the whole world.
    double MaxZoomAt(double x, double y)
    {
        const double fill = 0.9, deeper = 6, mostOnWorld = 192 * 1.5;
        double most = MaxZoomOf(tree[shownMap]);
        if (close == null || stitchBox is not { } box || tree[worldMap] is not { } world) return most;
        double bw = box.Right - box.Left, bh = box.Bottom - box.Top;
        if (close.CaveAt((box.Left + x * bw) * world.Width, (box.Top + y * bh) * world.Height) is not { } cave) return most;
        double fit = Math.Min(bw * world.Width / cave.Width, bh * world.Height / cave.Height); // (the zoom it fills the view at)
        return Math.Max(most, Math.Min(Math.Min(mostOnWorld * bw, most * deeper), fit * fill));
    }

    // The least zoom: the whole map, or on Azeroth with the sea chart, the whole chart (OpenMap's LeastZoom).
    double LeastZoom() =>
        shownMap == worldMap && ChartOnShown() is { } c ? Math.Min(1, Math.Min(MapCanvas.Width / c.Width, MapCanvas.Height / c.Height)) : 1;

    // The sea chart on the shown map's canvas, when it's drawn there.
    Rect? ChartOnShown()
    {
        if (ground?.ChartBox is not { } c || GroundLayer.Visibility != Visibility.Visible || stitchBox is not { } box
            || tree[worldMap] is not { } world)
            return null;
        double sx = MapCanvas.Width / ((box.Right - box.Left) * world.Width), sy = MapCanvas.Height / ((box.Bottom - box.Top) * world.Height);
        return new Rect((c.X - box.Left * world.Width) * sx, (c.Y - box.Top * world.Height) * sy, c.Width * sx, c.Height * sy);
    }

    // Zooming past a map's own level hands over to the map at the new level, at the same view (0 to 1 on the shown
    // map): out of a zone to its continent (out of a city to its zone), out of a continent to Azeroth; in from Azeroth
    // to the continent under the mouse, from a continent to the zone or city there once it fills the window, from a
    // zone to a city. True when it did.
    bool Handover(Rect view, Point mouse, bool zoomingIn)
    {
        if (tree[shownMap] is not { } shown) return false;
        // The maps are looked for on a zone's continent, or on the shown map itself.
        var level = shown is { Type: 3, Rect: not null } && tree[shown.Parent] is { Type: 2 } continent ? continent : shown;
        if (ViewOn(shown.Id, level.Id, view) is not { } onLevel) return false;
        MapEntry? to;
        if (zoomingIn)
        {
            if (tree.Convert(shown.Id, level.Id, mouse.X, mouse.Y) is not { } at) return false;
            // (from a zone, only into a city: the neighbours stay neighbours)
            to = tree.Holder(level.Id, at.X, at.Y, onLevel.Width, Land, c => shown.Type != 3 || c.Mask == null && c.Id != shown.Id);
        }
        else
        {
            if (view.Width <= 1) return false; // still inside the shown map
            if (level.Id != shown.Id && tree.Convert(shown.Id, level.Id, 0.5, 0.5) is { } middle)
                to = tree.Holder(level.Id, middle.X, middle.Y, onLevel.Width, Land, c => c.Id != shown.Id) ?? level; // a city's zone
            else
                to = shown.Rect != null ? tree[shown.Parent] : null; // a continent's Azeroth
        }
        if (to == null || to.Id == shown.Id || ViewOn(shown.Id, to.Id, view) is not { } there) return false;
        following = to.Id == playerMap;
        ShowMap(to.Id, there);
        return true;
    }

    // A view (0 to 1) on one map as the same part of another.
    Rect? ViewOn(int from, int to, Rect view) =>
        tree.Convert(from, to, view.Left, view.Top) is { } a && tree.Convert(from, to, view.Right, view.Bottom) is { } b
            ? new Rect(new Point(a.X, a.Y), new Point(b.X, b.Y))
            : null;

    // A pan the view can take: on the map, or with OpenMap's art on a zone, within Reach past its edges and on its
    // continent's art (past that is bare window: south of Booty Bay, kept centered on you, showed a black band). On
    // Azeroth with the sea chart, anywhere on the chart; and on every map, never past the chart's edge, as OpenMap.
    Vector Clamped(Vector to)
    {
        double w = MapCanvas.Width, h = MapCanvas.Height;
        double left = 0, right = w, top = 0, bottom = h; // the part of the canvas the view stays on
        var chart = ChartOnShown();
        if (PastEdges && tree[shownMap]?.Rect is { } own)
        {
            double cw = w / (own.Right - own.Left), ch = h / (own.Bottom - own.Top); // the continent's art box
            // (and always on the whole zone)
            left = Math.Min(0, Math.Max(-Reach * w, -own.Left * cw));
            right = Math.Max(w, Math.Min((1 + Reach) * w, (1 - own.Left) * cw));
            top = Math.Min(0, Math.Max(-Reach * h, -own.Top * ch));
            bottom = Math.Max(h, Math.Min((1 + Reach) * h, (1 - own.Top) * ch));
        }
        else if (chart is { } all && shownMap == worldMap) (left, right, top, bottom) = (all.Left, all.Right, all.Top, all.Bottom);
        double x = Keep(to.X, left, right, w), y = Keep(to.Y, top, bottom, h);
        if (chart is { } c) (x, y) = (Keep(x, c.Left, c.Right, w), Keep(y, c.Top, c.Bottom, h)); // (the chart wins)
        return new Vector(x, y);

        // a pan keeping the view on lo..hi of the canvas; centred on it when the view is wider
        double Keep(double pan, double lo, double hi, double size) =>
            size - hi * zoom > -lo * zoom ? (size - (lo + hi) * zoom) / 2 : Math.Clamp(pan, size - hi * zoom, -lo * zoom);
    }

    void ApplyZoom()
    {
        double w = MapCanvas.Width;
        pan = Clamped(pan);
        ZoomTransform.Matrix = new Matrix(zoom, 0, 0, zoom, pan.X, pan.Y);
        ArrowScale.ScaleX = ArrowScale.ScaleY = w / ArrowBase / zoom;
        pinScale.ScaleX = pinScale.ScaleY = pinZoom / zoom;
        UpdateTiles();
        bool grounded = ground != null && GroundLayer.Visibility == Visibility.Visible;
        if (grounded) ground!.SetZoom(WorldZoom()); // (the ground's layers for OpenMap's zoom)
        FadeCities();
        UpdateMinimap();
        // OpenMap's baked tiles at the zones' detail (less as a cave surfaces)
        TileLayer.Opacity = grounded ? 1 - Math.Pow(1 - ground!.ZoneDetail, 2) : 1;
        TileLayer.Visibility = TileLayer.Opacity > 0.003 ? Visibility.Visible : Visibility.Hidden;
    }

    void MouseMoved(MouseEventArgs e)
    {
        if (pressedAt is { } start && e.LeftButton == MouseButtonState.Pressed)
        {
            var moved = e.GetPosition(MapBox) - start;
            if (!dragging && moved.Length >= DragStart)
            {
                dragging = true;
                centered = false; // looking elsewhere: Find me (middle-click) or Back to me brings you back
                ShowBackToMe();
            }
            if (dragging)
            {
                double fit = MapBox.ActualWidth / MapCanvas.Width; // window units per map unit at zoom 1
                pan = panAtPress + moved / fit;
                ApplyZoom();
            }
        }
        mouse = e.GetPosition(MapCanvas);
        mouseInTipSpace = e.GetPosition(TipSpace);
        UpdateHover();
        UpdatePointer();
    }

    // Questie's pins on the shown map and every map under it that it places, under the arrow: Blizzard's markers
    // lowest, then objectives, quest givers, and turn-ins on top. With them the places from the game's tables
    // (dungeon doors, docks), on every map that shows them: one at a zone's edge shows on its neighbour too. A plugin on
    // in game that shows doors, or docks, takes their place.
    void DrawPins()
    {
        PinLayer.Children.Clear();
        drawn.Clear();
        pinZoom = zoom;
        pinScale.ScaleX = pinScale.ScaleY = 1;
        if (art != null && tree[shownMap] != null)
        {
            double unit = MapCanvas.Width / ArrowBase / zoom;
            var all = new List<Drawn>();
            var maps = PinMaps();
            double reach = PastEdges ? Reach : 0.01; // how far past the edges a place still shows
            var spots = new OnePerSpot(); // (the shown map's own copy first)
            foreach (int map in maps)
            {
                if (board.Pins(map) is not { } set) continue;
                foreach (var pin in set.Pins)
                    if (OnShown(map, pin.X, pin.Y) is { } at && spots.Take(pin, map, at.X, at.Y))
                        all.Add(new Drawn(pin, map, set.Set, at.X, at.Y, art.SizeOf(pin) * unit));
            }
            void Place(int map, double x, double y, string kind, double scale, List<(string, string)> lines,
                int? goes = null, Point? arrive = null)
            {
                if (tree.Convert(map, shownMap, x, y) is not { } at
                    || at.X < -reach || at.X > 1 + reach || at.Y < -reach || at.Y > 1 + reach)
                    return;
                // The same door placed on two zones' maps (Blackrock Mountain, on Searing Gorge's and Burning
                // Steppes') shows once.
                if (all.Any(d => d.Lines != null && d.Lines.SequenceEqual(lines)
                        && Math.Abs(d.X - at.X) < 0.03 && Math.Abs(d.Y - at.Y) < 0.03))
                    return;
                all.Add(new Drawn(new Pin(x, y, Pin.Place, 0, 255, 255, 255, 0), map, -1, at.X, at.Y,
                    16 * scale * 0.6 * unit, lines, PictureFor(kind), 0, goes, arrive));
            }
            foreach (var e in pluginDoors ? [] : places.Entrances) // (a plugin on in game shows them, by its own filters)
                Place(e.Map, e.X, e.Y, e.Instances.All(i => i.Raid) ? "raid" : "dungeon", 3.2,
                    e.Instances.Select(i => (i.Name, string.Join("  ·  ", new[] { Levels(i), e.Door }.Where(t => t != "")))).ToList());
            // A zone's exits, on its own map only: arrows toward the zone each road leads to. EllesmereUI's bold chevron
            // (it points right) on a dark edge, big enough to see; the game's own arrow (it points up) if that's gone.
            bool chevron = System.IO.File.Exists(System.IO.Path.Combine(art.AddOnsFolder, ExitChevron));
            string arrow = chevron ? "addon:" + ExitChevron + "|outline" : "a:poi-traveldirections-arrow";
            double turn = chevron ? -90 : 0, arrowSize = 16 * (chevron ? 2.0 : 1.8) * 0.6 * unit;
            if (tree[shownMap] is { Rect: { } here } zone)
                foreach (var exit in exits.Where(e => e.Map == shownMap))
                {
                    double angle = 0;
                    if (tree[exit.To]?.Rect is { } there && tree[zone.Parent] is { } continent && tree[exit.To]!.Parent == zone.Parent)
                    {
                        // Toward the other zone's middle, on the continent, at the map's own shape (3 wide by 2 high)
                        double px = here.Left + exit.X * (here.Right - here.Left), py = here.Top + exit.Y * (here.Bottom - here.Top);
                        double dx = ((there.Left + there.Right) / 2 - px) * continent.Width;
                        double dy = ((there.Top + there.Bottom) / 2 - py) * continent.Height;
                        angle = Math.Atan2(dx, -dy) * 180 / Math.PI; // the arrow points up; screen y runs down
                    }
                    all.Add(new Drawn(new Pin(exit.X, exit.Y, Pin.Place, 0, 255, 255, 255, 0), shownMap, -1, exit.X, exit.Y,
                        arrowSize, [($"To {tree[exit.To]?.Name ?? "map " + exit.To}", "")], arrow, angle + turn, exit.To));
                }
            // A dock that says where it sails is clicked over there, to the dock that sails back.
            foreach (var d in pluginTravel ? [] : places.Docks)
            {
                var back = places.Docks.FirstOrDefault(o => o.Map == d.To && o.To == d.Map && o.Kind == d.Kind);
                Place(d.Map, d.X, d.Y, d.Kind, 2.8, [(d.Route, d.Route.Contains(" to ") ? "" : d.Kind)],
                    d.To != 0 && tree[d.To] != null ? d.To : null, back != null ? new Point(back.X, back.Y) : null);
            }
            foreach (var d in all.OrderBy(d => Layer(d.Pin)))
            {
                var picture = d.Picture != null ? art.Picture(d.Picture, Colors.White)
                    : art.Icon(d.Pin, Color.FromRgb(d.Pin.R, d.Pin.G, d.Pin.B));
                if (picture == null) continue; // an icon type with no file: Questie draws it from a game texture
                AddPin(picture, d);
                drawn.Add(d);
            }
        }
        UpdateHover(); // the pins under the mouse may have changed
    }

    // In a dungeon: ForeverDungeonJournal's map of it, from the addon (none out of one, or without the journal), in place
    // of the world's. A new dungeon opens on the floor the journal's map last showed.
    void ReadDungeon()
    {
        var tips = board.Tips(DungeonInfo);
        if (tips.Contains(null)) return; // still coming: the last one stays
        var read = DungeonMap.Read(tips);
        if (read?.Name != dungeon?.Name) dungeonFloor = read?.Start ?? 1;
        dungeon = read;
        MapBox.Visibility = dungeon != null ? Visibility.Hidden : Visibility.Visible;
        DungeonBox.Visibility = dungeon != null ? Visibility.Visible : Visibility.Collapsed;
        Crumbs.Visibility = dungeon != null ? Visibility.Collapsed : Visibility.Visible;
        ZoneName.Text = dungeon?.Name ?? tree[shownMap]?.Name ?? ZoneName.Text;
        DrawDungeon();
    }

    // The floor shown, as the journal draws it, with its bosses and entrance (the journal's marker), and a tab for each
    // floor. A boss as the journal pins it (Journal.lua): its portrait, 0.095 of the map's height at the journal's own
    // size of 90%, in the minimap's tracking ring half again as big; the game's skull where the journal only draws one live.
    const double BossFace = 0.095 * 0.9 * DungeonMap.Height, BossRing = 1.55;
    const string TrackingRing = @"g:Interface\Minimap\MiniMap-TrackingBorder";

    void DrawDungeon()
    {
        DungeonCanvas.Children.Clear();
        DungeonFloors.Children.Clear();
        dungeonMarks.Clear();
        if (dungeon is not { } map || art == null) return;
        foreach (var piece in DungeonMap.Layout(map.Floors[dungeonFloor - 1]))
        {
            if (art.Picture(piece.Reference, Colors.White) is not { } picture) continue; // (loading: drawn again once in)
            int w = picture.PixelWidth, h = picture.PixelHeight;
            var crop = new Int32Rect(0, 0, Math.Clamp((int)Math.Round(piece.Crop.Width * w), 1, w),
                Math.Clamp((int)Math.Round(piece.Crop.Height * h), 1, h));
            var image = new Image
            {
                Source = crop.Width == w && crop.Height == h ? picture : new CroppedBitmap(picture, crop),
                Width = piece.Place.Width,
                Height = piece.Place.Height,
                Stretch = Stretch.Fill,
                Opacity = piece.Alpha,
            };
            Canvas.SetLeft(image, piece.Place.X);
            Canvas.SetTop(image, piece.Place.Y);
            DungeonCanvas.Children.Add(image);
        }
        var marks = map.Bosses.Select(b => b.Picture != null ? (b, "file:" + b.Picture, BossFace) : (b, "a:dungeonskull", 28.0)).ToList();
        if (map.Entrance is { } door) marks.Add((door, "a:dungeon", 34.0));
        foreach (var (mark, picture, side) in marks.Where(m => m.Item1.Floor == dungeonFloor))
        {
            var place = new Rect(mark.X * DungeonMap.Width - side / 2, mark.Y * DungeonMap.Height - side / 2, side, side);
            dungeonMarks.Add((mark, place));
            if (art.Picture(picture, Colors.White) is { } source) Mark(source, place);
            if (mark.Picture != null && art.Picture(TrackingRing, Colors.White) is { } ring) // (its top left 0.6 is the ring)
                Mark(new CroppedBitmap(ring, new Int32Rect(0, 0, (int)Math.Round(ring.PixelWidth * 0.6), (int)Math.Round(ring.PixelHeight * 0.6))),
                    Rect.Inflate(place, side * (BossRing - 1) / 2, side * (BossRing - 1) / 2));
        }
        for (int n = 1; n <= map.Floors.Count && map.Floors.Count > 1; n++)
        {
            int floor = n;
            var tab = new Button
            {
                Style = (Style)FindResource("Flat"),
                Content = $"Floor {n}",
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 4, 4),
                FontSize = 13,
                Foreground = n == dungeonFloor ? Gold : Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x0D, 0x0D, 0x0F)),
            };
            tab.Click += (_, _) =>
            {
                dungeonFloor = floor;
                DrawDungeon();
            };
            DungeonFloors.Children.Add(tab);
        }

        void Mark(ImageSource source, Rect place)
        {
            var image = new Image { Source = source, Width = place.Width, Height = place.Height, Stretch = Stretch.Fill };
            Canvas.SetLeft(image, place.X);
            Canvas.SetTop(image, place.Y);
            DungeonCanvas.Children.Add(image);
        }
    }

    // Over a boss or the entrance on the dungeon's map: its name.
    void ShowDungeonTip(Point? at)
    {
        TipList.Children.Clear();
        var names = at is { } p ? dungeonMarks.Where(m => m.Place.Contains(p)).Select(m => m.Mark.Name).Distinct().ToList() : [];
        foreach (var name in names)
            TipList.Children.Add(new TextBlock { Text = name, Foreground = Gold, FontWeight = FontWeights.SemiBold });
        if (names.Count == 0) TipBox.Visibility = Visibility.Collapsed;
        else PlaceTip();
    }

    // Your Questie options' picture for each pin type, as "<type> <file>" lines (1 node: kill objectives as dots).
    void ChooseIcons()
    {
        if (art == null) return;
        var files = new Dictionary<int, string>();
        foreach (var text in board.Tips(IconChoices))
            if (text?.Split(' ') is [var number, var file] && int.TryParse(number, out int icon)) files[icon] = file;
        if (art.Choose(files)) DrawPins();
    }

    void AddPin(ImageSource picture, Drawn d)
    {
        // Turned and scaled round its middle: scaled with the zoom since it was drawn, so it keeps its size on screen.
        var image = new Image { Source = picture, Width = d.Size, Height = d.Size, RenderTransformOrigin = new Point(0.5, 0.5) };
        image.RenderTransform = d.Angle != 0 ? new TransformGroup { Children = { new RotateTransform(d.Angle), pinScale } } : pinScale;
        Canvas.SetLeft(image, d.X * MapCanvas.Width - d.Size / 2);
        Canvas.SetTop(image, d.Y * MapCanvas.Height - d.Size / 2);
        PinLayer.Children.Add(image);
    }

    // A dungeon's levels for its tip: "15-24", "60", or a raid's; nothing where the game gives none.
    static string Levels(Instance i)
    {
        string levels = i.MinLevel <= 0 ? "" : i.MinLevel == i.MaxLevel ? $"{i.MinLevel}" : $"{i.MinLevel}-{i.MaxLevel}";
        return i.Raid ? (levels == "" ? "raid" : "raid, " + levels) : levels;
    }

    int Layer(Pin pin) => pin.Icon switch
    {
        >= Pin.Townsfolk and <= Pin.TownsfolkLast when art?.PictureOf(pin)?.StartsWith("a:waypoint") == true => 5, // your map pin, on top
        >= Pin.Townsfolk and <= Pin.TownsfolkLast => -1, // townsfolk, flight points and HandyNotes under every quest pin
        Pin.Place => -1,
        Pin.BlizzardMarker or Pin.BlizzardMarkerDone => 0,
        6 or 7 or 10 or 13 or 15 => 2,
        8 or 11 or 14 or 16 => 3,
        Pin.Corpse => 4, // over everything but your arrow
        _ => 1,
    };

    // What's under the mouse: the map a click would open, lit up, and a tip naming it or the quests of the pins there.
    void UpdateHover()
    {
        var target = mouse is { } at && !dragging && tree[shownMap] != null
            ? tree.Target(shownMap, at.X / MapCanvas.Width, at.Y / MapCanvas.Height, Land)
            : null;
        if (target?.Map.Id != hovered?.Map.Id)
        {
            hovered = target;
            DrawHighlight();
        }
        MapBox.Cursor = hovered != null || mouse is { } over && TopPin(over)?.Goes != null ? Cursors.Hand : null;
        ShowTip();
    }

    // The hovered map's land, faintly lit: its own outline, or for a continent on Azeroth its zones'. On a zone map a
    // neighbour's outline reaches in from the edge.
    void DrawHighlight()
    {
        HighlightLayer.Children.Clear();
        if (hovered is not { } target) return;
        double w = MapCanvas.Width, h = MapCanvas.Height;
        foreach (var (map, box) in tree.Outline(target.Map, target.Box))
        {
            var piece = new Rectangle
            {
                Width = (box.Right - box.Left) * w,
                Height = (box.Bottom - box.Top) * h,
                Fill = Gold,
                Opacity = map.Mask != null || map.Type == 3 ? 0.3 : 0.15,
                RadiusX = 4,
                RadiusY = 4,
            };
            // Its land; a city (no land outline) in OpenMap's outline of it, or a round fade: never its whole box.
            if (map.Mask != null) piece.OpacityMask = new ImageBrush(Picture(map.Mask));
            else if (map.Type == 3) piece.OpacityMask = CityCut(map.Id);
            Canvas.SetLeft(piece, box.Left * w);
            Canvas.SetTop(piece, box.Top * h);
            HighlightLayer.Children.Add(piece);
        }
    }

    // Whether a map's land outline covers a point on it (0 to 1); null when it has no outline.
    bool? Land(MapEntry map, double x, double y)
    {
        if (map.Mask == null) return null;
        if (!lands.TryGetValue(map.Mask, out var land))
        {
            var source = new FormatConvertedBitmap(Picture(map.Mask), PixelFormats.Bgra32, null, 0);
            int w = source.PixelWidth, h = source.PixelHeight;
            var bgra = new byte[w * h * 4];
            source.CopyPixels(bgra, w * 4, 0);
            var alpha = new byte[w * h];
            for (int i = 0; i < alpha.Length; i++) alpha[i] = bgra[i * 4 + 3];
            lands[map.Mask] = land = (alpha, w, h);
        }
        int px = Math.Clamp((int)(x * land.W), 0, land.W - 1), py = Math.Clamp((int)(y * land.H), 0, land.H - 1);
        return land.Alpha[py * land.W + px] > 64;
    }

    // Over a pin: the quest each pin there belongs to, with its progress. The pin on top under the mouse first, then
    // the others from the same map near it, nearest first, one line per tip. "Near" is Questie's: 1% of a zone map,
    // 4% on a continent, 6% on Azeroth, measured on the pins' own map. Over a map a click would open: its name.
    void ShowTip()
    {
        TipList.Children.Clear();
        Drawn? top = null;
        if (mouse is { } at && !dragging) top = TopPin(at);

        if (top != null)
        {
            double cluster = tree[shownMap]?.Type switch { <= 1 => 0.06, 2 => 0.04, _ => 0.01 };
            double Distance(Drawn d) => Math.Max(Math.Abs(d.Pin.X - top.Pin.X), Math.Abs(d.Pin.Y - top.Pin.Y));
            bool waiting = false;
            var tips = new List<(string Title, (string Detail, bool Place, string? Offer) Item)>();
            foreach (var d in drawn.Where(d => d.Map == top.Map && Distance(d) < cluster).OrderBy(Distance)
                         .DistinctBy(d => d.Lines != null ? $"place {d.Pin.X} {d.Pin.Y} {d.Pin.Icon}" : $"tip {d.Pin.Tip}"))
            {
                if (d.Lines != null) // a place from the game's tables: its own lines
                {
                    foreach (var (title, detail) in d.Lines) tips.Add((title, (detail, true, null)));
                    continue;
                }
                var text = board.Tip(d.Map, d.Set, d.Pin.Tip);
                if (text == null)
                {
                    waiting = true;
                    continue;
                }
                var parts = text.Split('\n', 2);
                tips.Add((parts[0], (parts.Length > 1 ? parts[1] : "", false, Offer(d.Pin.Icon))));
            }
            // A title once, its lines after it: the first on its line, the others each on one of their own
            foreach (var (title, items) in TipGroups.ByTitle(tips))
            {
                var line = new TextBlock { TextWrapping = TextWrapping.Wrap };
                line.Inlines.Add(new Run(title) { Foreground = Gold, FontWeight = FontWeights.SemiBold });
                string gap = "  ";
                foreach (var (detail, place, offer) in items.Where(i => i.Detail != "" || i.Offer != null))
                {
                    if (detail != "")
                    {
                        var run = new Run(gap + detail);
                        if (place) run.Foreground = Dim;
                        line.Inlines.Add(run);
                    }
                    if (offer != null) line.Inlines.Add(new Run((detail != "" ? "  " : gap) + offer) { Foreground = Dim });
                    gap = "\n";
                }
                TipList.Children.Add(line);
            }
            if (waiting)
                TipList.Children.Add(new TextBlock { Text = "Quest names on their way…", Foreground = Dim });
        }
        else if (hovered is { } target)
        {
            // The map a click opens, with its levels for you: "Durotar (1-10)"
            var name = new TextBlock();
            name.Inlines.Add(new Run(target.Map.Name) { Foreground = Gold, FontWeight = FontWeights.SemiBold });
            if (Levels(target.Map.Id) is { } levels) name.Inlines.Add(new Run(" " + levels.Text) { Foreground = levels.Color });
            TipList.Children.Add(name);
        }

        if (TipList.Children.Count == 0)
        {
            TipBox.Visibility = Visibility.Collapsed;
            return;
        }
        PlaceTip();
    }

    // The tip by the mouse, below and right of it, or the other side when that would run off the window.
    void PlaceTip()
    {
        TipBox.Visibility = Visibility.Visible;
        TipBox.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = TipBox.DesiredSize;
        var cursor = mouseInTipSpace;
        double x = cursor.X + 16, y = cursor.Y + 20;
        if (x + size.Width > TipSpace.ActualWidth) x = Math.Max(0, cursor.X - 8 - size.Width);
        if (y + size.Height > TipSpace.ActualHeight) y = Math.Max(0, cursor.Y - 8 - size.Height);
        Canvas.SetLeft(TipBox, x);
        Canvas.SetTop(TipBox, y);
    }

    // The pin drawn on top under a point of the map, if any.
    Drawn? TopPin(Point at) => drawn.LastOrDefault(d => Math.Abs(d.X * MapCanvas.Width - at.X) <= d.Size / 2 * pinZoom / zoom
        && Math.Abs(d.Y * MapCanvas.Height - at.Y) <= d.Size / 2 * pinZoom / zoom);

    // What a quest giver or turn-in pin offers; the icon says it on the map, the tip says it in words.
    static string? Offer(int icon) => icon switch
    {
        6 or 7 or 10 or 13 or 15 => "available",
        8 or 11 or 14 or 16 or Pin.BlizzardMarkerDone => "turn in",
        _ => null,
    };

    static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    BitmapImage Picture(string file)
    {
        if (pictures.TryGetValue(file, out var image)) return image;
        image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad; // read it all now, so the file isn't held open
        image.UriSource = new Uri(System.IO.Path.Combine(folder, file), UriKind.Absolute);
        image.EndInit();
        image.Freeze();
        return pictures[file] = image;
    }

    void Tick()
    {
        // Browsing another map with the mouse away from the app for a while: back to following you.
        if ((!following || !centered) && mouseLeft is { } left && DateTime.Now - left > IdleReturn) FindMe();
        ShowStatus();
    }

    void ShowStatus()
    {
        if ((problem ?? oldAddon ?? busy) is { } fix)
        {
            Status.Text = fix;
            return;
        }
        if (folder == "") return; // still building: the progress text stays
        // Without the game the map dims, and that says it.
        bool live = DateTime.Now - lastGood < Stale;
        Status.Text = !live ? ""
            : drawn.Count > 0 ? $"{drawn.Count} pins" + (noQuestie ? ", without Questie" : "")
            : noQuestie ? "no pins here, without Questie"
            : board.Pins(shownMap) == null ? "pins on their way" : "no pins here";
        MapBox.Opacity = live || render != null ? 1 : 0.5; // (a check's picture never reads the game)
    }
}
