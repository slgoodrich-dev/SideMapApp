using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SideMapApp;

/// <summary>
/// Shows the OpenMap tiles in view on a canvas laid over the shown map, at the detail the screen needs. Tiles loaded
/// already show at once; the rest come from a background thread. Until they're in, what was there stays: the tiles
/// of the last zoom, or the map's own art under them.
/// </summary>
sealed class StitchView
{
    const int Keep = 96; // tiles kept loaded: a tile is a megabyte, and a screenful some 30

    readonly Canvas layer;
    readonly OpenMapArt art;
    readonly Dictionary<(int L, int I, int J), Image> placed = new();
    readonly Dictionary<(int L, int I, int J), BitmapSource> loaded = new();
    readonly LinkedList<(int L, int I, int J)> used = new(); // loaded tiles, the longest unwanted first
    readonly object sync = new();
    readonly AutoResetEvent work = new(false);
    List<(int L, int I, int J)> queue = new(); // to load, the middle of the view first: shared with the loader
    HashSet<(int L, int I, int J)> wanted = new();
    Rect view;           // the part of Azeroth's map on screen (0 to 1)
    Rect mapBox;         // the shown map's box on Azeroth's map
    Size canvas;         // the shown map's size in canvas units
    double worldWidth, worldHeight;

    public StitchView(Canvas layer, OpenMapArt art)
    {
        this.layer = layer;
        this.art = art;
        var loader = new Thread(Load) { IsBackground = true, Name = "OpenMap tiles" };
        loader.SetApartmentState(ApartmentState.STA);
        loader.Start();
    }

    /// <summary>Takes every tile off: another map shows, or none of OpenMap's art goes on it.</summary>
    public void Clear()
    {
        layer.Children.Clear();
        placed.Clear();
        wanted = new();
        lock (sync) queue = new();
    }

    /// <summary>
    /// Shows the tiles over <paramref name="onScreen"/>, the part of Azeroth's map on screen, <paramref name="screenWidth"/>
    /// px across, on a map whose box on Azeroth's is <paramref name="box"/> and whose canvas is <paramref name="size"/>.
    /// </summary>
    public void Show(Rect onScreen, double screenWidth, Rect box, Size size, double worldW, double worldH)
    {
        if (box != mapBox || size != canvas) Clear(); // the tiles' places on the canvas changed
        (view, mapBox, canvas, worldWidth, worldHeight) = (onScreen, box, size, worldW, worldH);
        var (level, tiles) = art.InView(onScreen, screenWidth, worldW, worldH);
        wanted = tiles.Select(t => (level, t.I, t.J)).ToHashSet();
        var missing = new List<(int L, int I, int J)>();
        foreach (var key in wanted)
        {
            if (!loaded.TryGetValue(key, out var picture))
            {
                missing.Add(key);
                continue;
            }
            Place(key, picture);
            Use(key);
        }
        var middle = new Point(onScreen.X + onScreen.Width / 2, onScreen.Y + onScreen.Height / 2);
        missing.Sort((a, b) => Far(a, middle).CompareTo(Far(b, middle)));
        lock (sync) queue = missing;
        work.Set();
        Tidy();
    }

    double Far((int L, int I, int J) key, Point middle)
    {
        var box = art.Box(key.L, key.I, key.J, worldWidth, worldHeight);
        return Math.Abs(box.X + box.Width / 2 - middle.X) + Math.Abs(box.Y + box.Height / 2 - middle.Y);
    }

    void Place((int L, int I, int J) key, BitmapSource picture)
    {
        if (placed.ContainsKey(key)) return;
        var box = art.Box(key.L, key.I, key.J, worldWidth, worldHeight);
        double sx = canvas.Width / mapBox.Width, sy = canvas.Height / mapBox.Height;
        var image = new Image { Source = picture, Stretch = Stretch.Fill, Width = box.Width * sx, Height = box.Height * sy };
        Canvas.SetLeft(image, (box.X - mapBox.X) * sx);
        Canvas.SetTop(image, (box.Y - mapBox.Y) * sy);
        Panel.SetZIndex(image, -key.L); // finer tiles over coarser ones while both show
        layer.Children.Add(image);
        placed[key] = image;
    }

    // Takes off the tiles no longer wanted: at once when they're out of view, else once every wanted one is in, so a
    // zoom never shows a hole while the new level loads.
    void Tidy()
    {
        bool complete = wanted.All(placed.ContainsKey);
        foreach (var (key, image) in placed.ToList())
        {
            if (wanted.Contains(key)) continue;
            if (complete || !art.Box(key.L, key.I, key.J, worldWidth, worldHeight).IntersectsWith(view))
            {
                layer.Children.Remove(image);
                placed.Remove(key);
            }
        }
    }

    void Use((int L, int I, int J) key)
    {
        used.Remove(key);
        used.AddLast(key);
    }

    // The loader thread: reads the tiles asked for, nearest the middle of the view first.
    void Load()
    {
        while (true)
        {
            work.WaitOne();
            while (true)
            {
                (int L, int I, int J) key;
                lock (sync)
                {
                    if (queue.Count == 0) break;
                    key = queue[0];
                    queue.RemoveAt(0);
                }
                BitmapSource? picture = null;
                try
                {
                    picture = art.Picture(key.L, key.I, key.J);
                }
                catch (Exception e) // a tile that won't read: left out, noted in the error log
                {
                    Settings.LogError(e);
                }
                if (picture != null) layer.Dispatcher.BeginInvoke(() => Loaded(key, picture));
            }
        }
    }

    void Loaded((int L, int I, int J) key, BitmapSource picture)
    {
        loaded[key] = picture;
        Use(key);
        for (var node = used.First; node != null && loaded.Count > Keep;)
        {
            var next = node.Next;
            if (!placed.ContainsKey(node.Value) && !wanted.Contains(node.Value))
            {
                loaded.Remove(node.Value);
                used.Remove(node);
            }
            node = next;
        }
        if (!wanted.Contains(key)) return;
        Place(key, picture);
        Tidy();
    }
}
