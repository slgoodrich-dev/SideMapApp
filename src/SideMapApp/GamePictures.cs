using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BLPSharp;
using TACTSharp;

namespace SideMapApp;

/// <summary>
/// The game's own pictures for pins: by path ("g:Interface\Minimap\tracking\flightmaster"), by file ID ("f:133634"),
/// or by atlas name ("a:dungeon": a named piece of a bigger picture, listed in <paramref name="atlasFile"/> when the
/// maps were built). Read from the game's files: the first time, the game's storage opens in the background, which
/// takes a few seconds; each picture is then kept as a PNG in <paramref name="cacheFolder"/>, so later they load at
/// once. A path is only ever looked up by its hash in the game's files, never opened on disk.
/// </summary>
public sealed class GamePictures(string gamePath, string cacheFolder, string atlasFile)
{
    const long Budget = 64 << 20; // bytes of pixels kept: callers keep their own copies, and the rest read again fast
    readonly Dictionary<string, (byte[] Bgra, int W, int H)?> ready = new(); // null: the game has no such picture
    readonly Queue<string> kept = new(); // the pictures with pixels, oldest first, to let go past the budget
    long keptBytes;
    readonly Queue<string> wanted = new();
    bool loading;
    // One thread for every batch, the app's whole run: a thread for each made a new window with it (WPF's, for the
    // pictures), and one refused, as Windows does for a while now and then, crashed the app.
    Thread? loader;
    readonly AutoResetEvent wake = new(false);
    BuildInstance? build;
    Dictionary<string, (uint File, int W, int H, int Left, int Top, int Right, int Bottom)>? atlases;

    /// <summary>Raised, on the loading thread, when pictures asked for have come in.</summary>
    public event Action? Loaded;

    /// <summary>
    /// A picture as BGRA pixels; null while it's loading, or when the game has none by that name. Even one kept in the
    /// cache is read on the loading thread: a screenful of minimap pictures froze the map for half a second.
    /// </summary>
    public (byte[] Bgra, int W, int H)? Get(string reference)
    {
        lock (ready)
        {
            if (ready.TryGetValue(reference, out var art)) return art;
            if (wanted.Contains(reference)) return null;
            wanted.Enqueue(reference);
            if (loading) return null;
            loading = true;
            if (loader == null)
            {
                loader = new Thread(() => { while (true) { wake.WaitOne(); LoadWanted(); } }) { IsBackground = true, Name = "Game pictures" };
                loader.SetApartmentState(ApartmentState.STA); // (WPF's image encoder wants it)
                loader.Start();
            }
        }
        wake.Set();
        return null;
    }

    /// <summary>
    /// Lets go of a picture's pixels once the caller keeps its own copy (a minimap picture is a megabyte); asked for
    /// again, it's read from the cache.
    /// </summary>
    public void Forget(string reference)
    {
        lock (ready)
            if (ready.Remove(reference, out var art) && art is { } picture) keptBytes -= picture.Bgra.Length;
    }

    /// <summary>
    /// Whether a reference is one this class reads: a game path of plain path characters, a file ID, or an atlas name.
    /// </summary>
    public static bool Readable(string reference) =>
        reference.StartsWith("f:") && uint.TryParse(reference[2..], out _)
        || reference.StartsWith("g:") && reference.Length > 2
            && reference[2..].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '\\' or '/')
        || reference.StartsWith("a:") && reference.Length > 2
            && reference[2..].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '!' or '.');

    void LoadWanted()
    {
        var lastSaid = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            string reference;
            lock (ready)
            {
                if (wanted.Count == 0)
                {
                    loading = false;
                    return;
                }
                // (left in the queue while it's read: asked for again meanwhile, as the map does each time the view
                // moves, it isn't read twice, and counted twice against the budget)
                reference = wanted.Peek();
            }
            var art = Cached(reference);
            bool fromGame = art == null;
            if (fromGame)
            {
                try
                {
                    build ??= GameData.OpenBuild(gamePath);
                    if (!Readable(reference)) art = null;
                    else if (reference.StartsWith("a:")) art = Atlas(reference[2..]);
                    else if (FileId(reference) is uint id) art = Picture(id);
                }
                catch (Exception e) // a picture the game can't give: drawn as nothing, noted in the error log
                {
                    Settings.LogError(e);
                }
            }
            // Ready before its file is written, so nothing reads the file half done; written under another name and
            // moved into place, so a later run never finds half a file either. Said in batches, a tenth of a second
            // apart at most, so a screenful coming in doesn't redraw the map for each one.
            bool last;
            lock (ready)
            {
                wanted.Dequeue();
                ready[reference] = art;
                last = wanted.Count == 0;
                // Past the budget the oldest go: pictures a view had asked for and left before they came, as a rule
                if (art is { } added)
                {
                    keptBytes += added.Item1.Length;
                    kept.Enqueue(reference);
                }
                while (keptBytes > Budget && kept.TryDequeue(out var oldest))
                    if (ready.Remove(oldest, out var gone) && gone is { } pixels) keptBytes -= pixels.Bgra.Length;
            }
            if (last || lastSaid.ElapsedMilliseconds > 100)
            {
                Loaded?.Invoke();
                lastSaid.Restart();
            }
            if (fromGame && art is { } picture)
            {
                try
                {
                    Directory.CreateDirectory(cacheFolder);
                    string file = CacheFile(reference), part = file + ".part";
                    GameData.SavePng(part, picture.Item1, picture.Item2, picture.Item3);
                    File.Move(part, file, overwrite: true);
                }
                catch (IOException e) // not kept: read from the game again next time
                {
                    Settings.LogError(e);
                }
            }
        }
    }

    // A picture kept from an earlier read; null when there's none, or it won't read (it's read from the game again).
    (byte[], int, int)? Cached(string reference)
    {
        var file = CacheFile(reference);
        if (!File.Exists(file)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // read it all now, so the file isn't held open
            image.UriSource = new Uri(file);
            image.EndInit();
            var source = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
            source.CopyPixels(pixels, source.PixelWidth * 4, 0);
            return (pixels, source.PixelWidth, source.PixelHeight);
        }
        catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException)
        {
            return null;
        }
    }

    (byte[], int, int) Picture(uint id)
    {
        using var stream = new MemoryStream(build!.OpenFileByFDID(id));
        var pixels = new BLPFile(stream).GetPixels(0, out int w, out int h);
        return (pixels, w, h);
    }

    // A named piece of one of the game's picture sheets, cut out. The sheet may be stored smaller than the atlas table
    // measures it: the cut scales with it.
    (byte[], int, int)? Atlas(string name)
    {
        atlases ??= File.Exists(atlasFile)
            ? File.ReadLines(atlasFile).Select(line => line.Split('\t')).Where(f => f.Length == 8)
                .GroupBy(f => f[0]).ToDictionary(g => g.Key, g =>
                {
                    var f = g.First();
                    return (uint.Parse(f[1]), int.Parse(f[2]), int.Parse(f[3]), int.Parse(f[4]), int.Parse(f[5]),
                        int.Parse(f[6]), int.Parse(f[7]));
                })
            : [];
        if (!atlases.TryGetValue(name.ToLowerInvariant(), out var piece)) return null;
        var (sheet, sw, sh) = Picture(piece.File);
        double fx = (double)sw / piece.W, fy = (double)sh / piece.H;
        int left = (int)Math.Round(piece.Left * fx), top = (int)Math.Round(piece.Top * fy);
        int w = Math.Max(1, (int)Math.Round((piece.Right - piece.Left) * fx));
        int h = Math.Max(1, (int)Math.Round((piece.Bottom - piece.Top) * fy));
        if (left + w > sw || top + h > sh) return null;
        var cut = new byte[w * h * 4];
        for (int y = 0; y < h; y++) Buffer.BlockCopy(sheet, ((top + y) * sw + left) * 4, cut, y * w * 4, w * 4);
        return (cut, w, h);
    }

    // The file ID a reference names: its own number, or the one the game files list for its path.
    uint? FileId(string reference)
    {
        if (!Readable(reference)) return null;
        if (reference.StartsWith("f:")) return uint.Parse(reference[2..]);
        string path = reference[2..].Replace('/', '\\');
        if (!path.EndsWith(".blp", StringComparison.OrdinalIgnoreCase)) path += ".blp";
        var entries = build!.Root!.GetEntriesByLookup(new Jenkins96().ComputeHash(path));
        return entries.Count > 0 ? entries[0].fileDataID : null;
    }

    string CacheFile(string reference) =>
        Path.Combine(cacheFolder, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(reference))) + ".png");
}
