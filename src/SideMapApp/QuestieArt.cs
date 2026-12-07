using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BLPSharp;

namespace SideMapApp;

/// <summary>
/// Questie's own pin pictures, from its Icons folder, tinted the way Questie tints them (its per-quest objective
/// colors multiply the picture). Sizes follow Questie's rule: 16 x the icon type's scale x its 0.6 world map scale.
/// The picture for each icon type is Questie's default unless your Questie options chose another (the addon sends
/// those choices); a choice the app can't draw falls back to the default. Townsfolk pins (vendors, trainers ...) get
/// their pictures from the list the addon sends: Questie's own, the game's through <paramref name="gamePicture"/>, or
/// HandyNotes' (<see cref="HandyPicture"/>).
/// The places the app draws itself (docks, dungeon doors) use the game's own pictures, the ones EllesmereUI's Map
/// Markers picked.
/// </summary>
public sealed class QuestieArt(string iconFolder, Func<string, (byte[] Bgra, int W, int H)?>? gamePicture = null)
{
    // Questie.ICON_TYPE_* to the file Questie draws (Questie.lua's Questie.icons).
    static readonly Dictionary<int, string> Files = new()
    {
        [1] = "slay", [2] = "loot", [3] = "event", [4] = "object", [5] = "chatbubblegossipicon", [6] = "available",
        [7] = "available_gray", [8] = "complete", [10] = "repeatable", [11] = "repeatable_complete", [12] = "incomplete",
        [13] = "eventquest", [14] = "eventquest_complete", [15] = "pvpquest", [16] = "pvpquest_complete",
        [17] = "interact", [19] = "mount_up", [20] = "node_fish", [21] = "node_herb", [22] = "node_ore", [23] = "chest",
        [24] = "petbattle", [Pin.Corpse] = "grave",
    };

    // Blizzard's quest marker (62, 63), as the game's map draws it (Blizzard_POIButton): its round button with the
    // in-progress "..." or the turn-in "?" over it. The dark round look keeps it from passing for Questie's yellow
    // turn-in "?".
    const string MarkerButton = "a:ui-questpoi-questnumber", MarkerGoing = "a:quest-in-progress-icon-yellow",
        MarkerDone = "a:ui-questicon-turnin-normal";

    // Your corpse as the game's map draws it, when Questie's tombstone isn't there: a cell of its POI icons
    // (DeathMapDataProvider.xml), as shares of the picture across and down.
    const string PoiIcons = @"g:Interface\Minimap\POIIcons";
    static readonly (double Left, double Right, double Top, double Bottom) CorpseCell =
        (0.56640625, 0.6328125, 0.001953125, 0.03515625);

    readonly Dictionary<(string, Color), BitmapSource?> tinted = new();
    readonly Dictionary<string, (byte[] Bgra, int W, int H)?> loaded = new();
    Dictionary<int, string> chosen = new(); // icon type = the file your Questie options picked
    Dictionary<int, string> townsfolk = new(); // picture number (0-119) = the picture: "q:name", "g:path", "f:id", "h:...

    /// <summary>Questie's default file for an icon type.</summary>
    public static string? FileFor(int icon) => Files.GetValueOrDefault(icon);

    /// <summary>The file drawn for an icon type: your Questie choice, or the default.</summary>
    public string? FileOf(int icon) => chosen.TryGetValue(icon, out var file) ? file : FileFor(icon);

    /// <summary>
    /// Takes your Questie options' pictures, by icon type. True when they changed what's drawn. Only bare names count:
    /// they come off the screen, where anything could draw, so a path ("..\..", "\\server") is never a file to open.
    /// </summary>
    public bool Choose(IReadOnlyDictionary<int, string> files)
    {
        var safe = files.Where(f => BareName(f.Value)).ToDictionary(f => f.Key, f => f.Value);
        if (safe.Count == chosen.Count && safe.All(f => chosen.TryGetValue(f.Key, out var had) && had == f.Value))
            return false;
        chosen = safe;
        return true;
    }

    /// <summary>
    /// Takes the picture pins' pictures, in their numbered order. True when they changed what's drawn. Like the icon
    /// choices they come off the screen, so only references this app reads are kept. One still on its way keeps the
    /// picture it had: the addon never renumbers a picture.
    /// </summary>
    public bool Townsfolk(IReadOnlyList<string?> pictures)
    {
        var next = new Dictionary<int, string>();
        for (int i = 0; i < pictures.Count && i < Pictures; i++)
            if (pictures[i] is not { } picture)
            {
                // On its way (after a reload, say): a picture keeps its number, so the one before is still right
                if (townsfolk.TryGetValue(i, out var had)) next[i] = had;
            }
            else if (picture.StartsWith("q:") && BareName(picture[2..]) || GamePictures.Readable(picture)
                    || HandyPicture.Parse(picture) != null)
                next[i] = picture;
        if (next.Count == townsfolk.Count && next.All(p => townsfolk.TryGetValue(p.Key, out var had) && had == p.Value))
            return false;
        townsfolk = next;
        return true;
    }

    const int Pictures = 120; // picture pins' pictures: 30 icons, and the overlay bits counting thirties

    /// <summary>The picture a picture pin is drawn with, as the addon named it; null for any other pin.</summary>
    public string? PictureOf(Pin pin) => pin.PictureNumber is int n ? townsfolk.GetValueOrDefault(n) : null;

    /// <summary>A flight point's pin: the addon names a game atlas only for flight points and your map pin.</summary>
    public bool FlightPoint(Pin pin) => PictureOf(pin) is { } p && p.StartsWith("a:") && !p.StartsWith("a:waypoint");

    /// <summary>
    /// A pin's size in units of a 1002-wide map: Questie's (<see cref="Size"/>), a flight point or your map pin twice a
    /// townsfolk pin, and a HandyNotes pin HandyNotes' 12 x its scale, at the 0.6 against Questie's 0.7 the app draws
    /// Questie's at, as far as its glow reaches.
    /// </summary>
    public double SizeOf(Pin pin)
    {
        if (PictureOf(pin) is { } p && HandyPicture.Parse(p) is { } handy) return 12 * handy.Scale * handy.Reach * 0.6 / 0.7;
        return Size(pin.Icon) * (FlightPoint(pin) || PictureOf(pin)?.StartsWith("a:waypoint") == true ? 2 : 1);
    }

    /// <summary>
    /// A pin's picture in a color: a picture pin's own, a quest started by an item or object Questie's bag or cog
    /// (<see cref="Starter"/>), any other its icon type's.
    /// </summary>
    public BitmapSource? Icon(Pin pin, Color tint)
    {
        if (pin.PictureNumber is int n) return townsfolk.TryGetValue(n, out var picture) ? Picture(picture, tint) : null;
        if (pin.Icon < Pin.Place && pin.Overlay is 1 or 2) return Starter(pin.Overlay, pin.Icon, tint);
        return Icon(pin.Icon, tint);
    }

    /// <summary>A picture name with nothing but letters, digits and underscores: a file in the Icons folder, no more.</summary>
    public static bool BareName(string name) =>
        name.Length is > 0 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>Questie's scale for an icon type: quest givers and turn-ins 1.2, events 1.35, objectives 1.</summary>
    public static double Scale(int icon) => icon switch
    {
        3 => 1.35,
        Pin.Corpse => 1.6, // your corpse: Questie's tombstone, a little bigger so it stands out
        6 or 7 or 8 or 10 or 11 or 12 or 13 or 14 or 15 or 16 => 1.2,
        // The game's button has a wider clear edge than Questie's copy of it had (0.64 of its square to 0.75), so it's
        // drawn bigger to show as big as that copy did at 1.2.
        Pin.BlizzardMarker or Pin.BlizzardMarkerDone => 1.4,
        >= Pin.Townsfolk and <= Pin.TownsfolkLast => 1.2, // Questie's townsfolk scale
        _ => 1.0,
    };

    /// <summary>The pin's size in units of a 1002-wide map: Questie's 16 x scale x 0.6.</summary>
    public static double Size(int icon) => 16 * Scale(icon) * 0.6;

    /// <summary>The picture for an icon type in a color, or null when there's no file for it.</summary>
    public BitmapSource? Icon(int icon, Color tint)
    {
        if (icon is >= Pin.Townsfolk and <= Pin.TownsfolkLast)
            return townsfolk.TryGetValue(icon - Pin.Townsfolk, out var picture) ? Picture(picture, tint) : null;
        if (icon is Pin.BlizzardMarker or Pin.BlizzardMarkerDone)
            return Layered(MarkerButton, icon == Pin.BlizzardMarker ? MarkerGoing : MarkerDone);
        var file = FileOf(icon);
        if (file == null) return null;
        if (icon == Pin.Corpse && Load(file) == null) return Cell(PoiIcons, CorpseCell);
        if (tinted.TryGetValue((file, tint), out var image)) return image;
        var art = Load(file) ?? (FileFor(icon) is { } fallback ? Load(fallback) : null);
        image = art == null ? null : Bitmap(Tint(art.Value.Bgra, tint), art.Value.W, art.Value.H);
        return tinted[(file, tint)] = image;
    }

    /// <summary>
    /// A picture by reference: "q:name" from Questie's Icons folder, "file:path" whole from an addon's folder or the
    /// game's files (a name HandyPicture.Trusted allows), or the game's ("a:" atlas, "g:" path, "f:" file).
    /// Null while a game picture loads (asked again on the next draw), or when there's none.
    /// </summary>
    public BitmapSource? Picture(string reference, Color tint)
    {
        if (tinted.TryGetValue((reference, tint), out var drawn)) return drawn;
        if (HandyPicture.Parse(reference) is { } handy)
            return handy.Draw(HandyFile) is { } made ? tinted[(reference, tint)] = Bitmap(made.Bgra, made.W, made.H) : null;
        var pixels = reference.StartsWith("q:") ? Load(reference[2..])
            : reference.StartsWith("addon:") ? LoadAddOnFile(reference[6..])
            : reference.StartsWith("file:") ? HandyPicture.Trusted(reference[5..]) ? HandyFile(reference[5..]) : null
            : gamePicture?.Invoke(reference);
        if (pixels == null) return null;
        return tinted[(reference, tint)] = Bitmap(Tint(pixels.Value.Bgra, tint), pixels.Value.W, pixels.Value.H);
    }

    // One of the game's pictures with another centered over it. Null while either loads: asked again on the next draw.
    BitmapSource? Layered(string under, string over)
    {
        if (tinted.TryGetValue((under + " " + over, Colors.White), out var drawn)) return drawn;
        if (gamePicture?.Invoke(under) is not { } back || gamePicture(over) is not { } front) return null;
        var pixels = (byte[])back.Bgra.Clone();
        Pixels.Draw(pixels, back.W, back.H, front.Bgra, front.W, front.H, (back.W - front.W) / 2, (back.H - front.H) / 2, blend: true);
        return tinted[(under + " " + over, Colors.White)] = Bitmap(pixels, back.W, back.H);
    }

    // A cell of one of the game's pictures, its edges as shares of the picture. Null while it loads, as Layered.
    BitmapSource? Cell(string sheet, (double Left, double Right, double Top, double Bottom) cell)
    {
        if (tinted.TryGetValue((sheet + " " + cell, Colors.White), out var drawn)) return drawn;
        if (gamePicture?.Invoke(sheet) is not { } all) return null;
        int left = (int)Math.Round(cell.Left * all.W), top = (int)Math.Round(cell.Top * all.H);
        int w = (int)Math.Round(cell.Right * all.W) - left, h = (int)Math.Round(cell.Bottom * all.H) - top;
        var cut = new byte[w * h * 4];
        for (int y = 0; y < h; y++) Buffer.BlockCopy(all.Bgra, ((top + y) * all.W + left) * 4, cut, y * w * 4, w * 4);
        return tinted[(sheet + " " + cell, Colors.White)] = Bitmap(cut, w, h);
    }

    /// <summary>
    /// A quest started by an item (1) or an object (2), as Questie draws it (QuestieFrame.lua's _GetStarterLook and
    /// _ShowStarterBadge): its own loot bag or cogwheel in the pin's color, with the quest's icon as a badge 0.62 of
    /// its size in the top-right corner, set in 0.07 on the bag (which leaves its corner empty).
    /// </summary>
    public BitmapSource? Starter(int starter, int icon, Color tint)
    {
        const double Badge = 0.62;
        string under = starter == 1 ? "loot" : "object";
        var key = (under + " " + FileOf(icon), tint);
        if (tinted.TryGetValue(key, out var drawn)) return drawn;
        if (Load(under) is not { } back || Icon(icon, Colors.White) is not { } badge) return null;
        double inset = starter == 1 ? 0.07 : 0;
        int bw = (int)Math.Round(back.W * Badge), bh = (int)Math.Round(back.H * Badge);
        var small = new FormatConvertedBitmap(new TransformedBitmap(badge,
            new ScaleTransform((double)bw / badge.PixelWidth, (double)bh / badge.PixelHeight)), PixelFormats.Bgra32, null, 0);
        var front = new byte[small.PixelWidth * small.PixelHeight * 4];
        small.CopyPixels(front, small.PixelWidth * 4, 0);
        var pixels = Tint(back.Bgra, tint);
        Pixels.Draw(pixels, back.W, back.H, front, small.PixelWidth, small.PixelHeight,
            (int)Math.Round((1 - Badge - inset) * back.W), (int)Math.Round(inset * back.H), blend: true);
        return tinted[key] = Bitmap(pixels, back.W, back.H);
    }

    /// <summary>Multiplies each pixel by the color, as the game does with a vertex color.</summary>
    public static byte[] Tint(byte[] bgra, Color tint)
    {
        var copy = (byte[])bgra.Clone();
        if (tint == Colors.White) return copy;
        for (int i = 0; i < copy.Length; i += 4)
        {
            copy[i] = (byte)(copy[i] * tint.B / 255);
            copy[i + 1] = (byte)(copy[i + 1] * tint.G / 255);
            copy[i + 2] = (byte)(copy[i + 2] * tint.R / 255);
        }
        return copy;
    }

    /// <summary>The AddOns folder, which Questie's Icons folder is two below.</summary>
    public string AddOnsFolder => Path.GetDirectoryName(Path.GetDirectoryName(iconFolder.TrimEnd('\\'))) ?? "";

    // A picture in another addon's folder, by its path under AddOns: the app's own fixed choice (EllesmereUI's arrow),
    // never a name off the strip. "|outline" gives it a dark edge, so a white picture stands out on the parchment.
    (byte[] Bgra, int W, int H)? LoadAddOnFile(string reference)
    {
        if (loaded.TryGetValue("addon:" + reference, out var art)) return art;
        bool outline = reference.EndsWith("|outline");
        var path = Path.Combine(AddOnsFolder, outline ? reference[..^8] : reference);
        if (File.Exists(path) && path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            var source = new FormatConvertedBitmap(new BitmapImage(new Uri(path)), PixelFormats.Bgra32, null, 0);
            var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
            source.CopyPixels(pixels, source.PixelWidth * 4, 0);
            art = outline ? Outline(pixels, source.PixelWidth, source.PixelHeight) : (pixels, source.PixelWidth, source.PixelHeight);
        }
        return loaded["addon:" + reference] = art;
    }

    /// <summary>A picture on a dark edge two pixels wide, on a canvas grown to hold it.</summary>
    public static (byte[] Bgra, int W, int H) Outline(byte[] bgra, int w, int h)
    {
        const int Edge = 2;
        int ow = w + 2 * Edge, oh = h + 2 * Edge;
        var alpha = new byte[ow * oh];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) alpha[(y + Edge) * ow + x + Edge] = bgra[(y * w + x) * 4 + 3];
        var edge = Pixels.Grow(alpha, ow, oh, Edge);
        var result = new byte[ow * oh * 4];
        for (int i = 0; i < edge.Length; i++) result[i * 4 + 3] = (byte)(edge[i] * 0.85); // black, mostly solid
        var picture = new byte[ow * oh * 4];
        for (int y = 0; y < h; y++) Buffer.BlockCopy(bgra, y * w * 4, picture, ((y + Edge) * ow + Edge) * 4, w * 4);
        Pixels.Draw(result, ow, oh, picture, ow, oh, 0, 0, blend: true);
        return (result, ow, oh);
    }

    // Prefers the .blp Questie itself draws; a few icons only come as .png, and the node and "mono" ones as .tga.
    (byte[] Bgra, int W, int H)? Load(string name)
    {
        if (!BareName(name)) return null;
        if (loaded.TryGetValue(name, out var art)) return art;
        return loaded[name] = ReadFile(Path.Combine(iconFolder, name));
    }

    // A HandyNotes picture's file (HandyPicture vetted its name): a game file by ID, a file in an addon's folder by
    // its path under Interface\AddOns, or else a game file by its path.
    (byte[] Bgra, int W, int H)? HandyFile(string file)
    {
        const string AddOns = @"Interface\AddOns\";
        if (file.All(char.IsAsciiDigit)) return gamePicture?.Invoke("f:" + file);
        var path = file.Replace('/', (char)92); // (a backslash)
        if (!path.StartsWith(AddOns, StringComparison.OrdinalIgnoreCase)) return gamePicture?.Invoke("g:" + path);
        if (loaded.TryGetValue("addon:" + path, out var art)) return art;
        return loaded["addon:" + path] = InAddOns(AddOnsFolder, path[AddOns.Length..]) is { } full ? ReadFile(full) : null;
    }

    /// <summary>
    /// A path under the AddOns folder as a full path, or null when it would lead out of it ("\x" would be the drive's
    /// root to Path.Combine).
    /// </summary>
    public static string? InAddOns(string addOnsFolder, string path)
    {
        var full = Path.GetFullPath(Path.Combine(addOnsFolder, path));
        var inside = Path.GetFullPath(addOnsFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(inside, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    // A picture file, by its path without the ending: .blp, .png or .tga, as the game would take it.
    static (byte[] Bgra, int W, int H)? ReadFile(string path)
    {
        (byte[] Bgra, int W, int H)? art = null;
        var blp = path + ".blp";
        var png = path + ".png";
        var tga = path + ".tga";
        if (File.Exists(blp))
        {
            using var stream = File.OpenRead(blp);
            var pixels = new BLPFile(stream).GetPixels(0, out int w, out int h);
            art = (pixels, w, h);
        }
        else if (File.Exists(png))
        {
            var source = new FormatConvertedBitmap(new BitmapImage(new Uri(png)), PixelFormats.Bgra32, null, 0);
            var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
            source.CopyPixels(pixels, source.PixelWidth * 4, 0);
            art = (pixels, source.PixelWidth, source.PixelHeight);
        }
        else if (File.Exists(tga))
        {
            art = Tga.Read(File.ReadAllBytes(tga));
        }
        return art;
    }

    static BitmapSource Bitmap(byte[] bgra, int w, int h)
    {
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
        image.Freeze();
        return image;
    }
}
