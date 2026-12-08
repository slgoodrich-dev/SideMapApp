namespace SideMapApp;

/// <summary>What the SideMap addon's flags byte says about the player.</summary>
[Flags]
public enum StripFlags
{
    None = 0,
    InCombat = 1,
    Dead = 2,
    InInstance = 4,
    NoPosition = 8,      // the game gives no position here (instances, some boats)
    HiddenPosition = 16, // the game hid the position as a secret value
    NoFacing = 32,
    NoQuestie = 64,      // Questie isn't loaded, or is switched off (/sidemap questie): Blizzard's quest markers only
    NoOpenMap = 128,     // OpenMap isn't loaded, or is switched off (/sidemap openmap): the game's own map
}

/// <summary>
/// One map pin: where it is on the map (0 to 1), Questie's icon number (1-24, or 62/63 for Blizzard's quest marker),
/// the overlay (on Questie's pins 1 bag, 2 cog; on picture pins the thirties of the picture's number), Questie's color
/// for it, and the number of its tip in its pin set.
/// </summary>
public sealed record Pin(double X, double Y, int Icon, int Overlay, byte R, byte G, byte B, int Tip)
{
    public const int BlizzardMarker = 62, BlizzardMarkerDone = 63;

    /// <summary>32-61: a picture pin (Questie's townsfolk, flight points, HandyNotes ...), with picture PictureNumber.</summary>
    public const int Townsfolk = 32, TownsfolkLast = 61;

    /// <summary>A picture pin's picture (0-119): Icon - 32, plus 30 for each of the overlay bits' count. Null otherwise.</summary>
    public int? PictureNumber => Icon is >= Townsfolk and <= TownsfolkLast ? Icon - Townsfolk + 30 * Overlay : null;

    /// <summary>Your corpse, while you're a ghost.</summary>
    public const int Corpse = 31;

    /// <summary>A place the app draws itself, not off the strip: a dock, a tram, a portal, a dungeon or raid door.</summary>
    public const int Place = 25;
}

/// <summary>
/// The pins riding on one update: the map they're on, which of its sets they belong to, where in it they start, and
/// how many it has.
/// </summary>
public sealed record PinPacket(int Map, int Set, int First, int Count, IReadOnlyList<(int Index, Pin Pin)> Items);

/// <summary>
/// One piece of a tip's text: the pin set whose tip numbers it uses, which tip it is of how many, where in the text
/// the piece starts (a multiple of 8 bytes), whether it holds the text's end, the tip's stamp (it moves on when the
/// text changes), and 16 or 40 bytes of UTF-8, padded with zeros past the end. A count of 0: no tips.
/// </summary>
public sealed record TipPacket(int PinSet, int Index, int Count, int Offset, bool Last, int Stamp, byte[] Chunk);

/// <summary>One slot of an update: one map's pins (or none, with 40 bytes of tip text in their place) and a tip piece.</summary>
public sealed record Slot(PinPacket Pins, TipPacket Tip);

/// <summary>One update read off the strip: you, and five slots, each about one map.</summary>
public sealed record StripState(int Counter, int Map, double X, double Y, double FacingRadians, StripFlags Flags,
    IReadOnlyList<Slot> Slots)
{
    public bool HasPosition => Map != 0 && (Flags & (StripFlags.NoPosition | StripFlags.HiddenPosition)) == 0;
    public bool HasFacing => (Flags & StripFlags.NoFacing) == 0;
}

public enum StripError { None, NoSync, BadChecksum, WrongVersion }

/// <summary>
/// Reads the strip the SideMap addon draws along the top of the game, from the left corner: 364 blocks of 4x4
/// physical pixels. 4 sync blocks (white, black, white, black), 4 calibration grays (0, 85, 170, 255) as they arrive
/// on screen, then 356 data blocks at 2 bits per color channel carrying 267 bytes: version, counter, your map (2),
/// x (2), y (2), facing, flags; then five slots of 51 bytes, each about one map, any map: its ID (2), pin set, first
/// pin index (2; 65535: text in place of the pins), pin count (2), three pins of 8 bytes (x 2, y 2, icon and overlay,
/// color as 5-6-5 bits, tip number) or 24 bytes of tip text, the tip header (tip number, tip count, the piece's place
/// in the text with 4 added when it holds the end, stamp), 16 bytes of tip text; and a Fletcher-style checksum, both
/// sums. The layout lives in SideMap.lua; keep the two in step.
/// </summary>
public static class Strip
{
    public const int Block = 4;       // physical pixels per block side
    public const int Blocks = 364;
    public const int Width = Blocks * Block;
    public const int Height = Block;
    public const int Version = 8;     // the layout this app reads
    public const int TextInPins = 65535; // a slot's first pin index when it carries tip text in place of pins
    const int Fixed = 8;              // sync and calibration blocks
    const int Bytes = 267;
    const int Slots = 5, SlotStart = 10, SlotBytes = 51;
    const int PinsPerSlot = 3, PinBytes = 8, PinStart = 7;
    const int TipStart = 31, TipChunk = 16;

    /// <summary>
    /// Decodes one capture of the strip: <paramref name="bgra"/> is <see cref="Width"/> x <see cref="Height"/>
    /// pixels, top-down, 4 bytes each (blue, green, red, alpha). Only each block's middle pixel is read, clear of
    /// any blending at its edges.
    /// </summary>
    public static (StripState? State, StripError Error, int Version) Decode(ReadOnlySpan<byte> bgra)
    {
        Span<int> r = stackalloc int[Blocks], g = stackalloc int[Blocks], b = stackalloc int[Blocks];
        int row = Block / 2 * Width * 4;
        for (int i = 0; i < Blocks; i++)
        {
            int at = row + (i * Block + Block / 2) * 4;
            b[i] = bgra[at];
            g[i] = bgra[at + 1];
            r[i] = bgra[at + 2];
        }

        if (Min(r[0], g[0], b[0]) < 200 || Max(r[1], g[1], b[1]) > 55
            || Min(r[2], g[2], b[2]) < 200 || Max(r[3], g[3], b[3]) > 55)
            return (null, StripError.NoSync, 0);

        // Read against the grays as they arrived: Forever shifts colors a few levels.
        Span<int> calibration = stackalloc int[4];
        for (int k = 0; k < 4; k++) calibration[k] = (r[4 + k] + g[4 + k] + b[4 + k]) / 3;

        Span<byte> data = stackalloc byte[Bytes];
        int bit = 0;
        for (int i = Fixed; i < Blocks && bit < Bytes * 8; i++)
        {
            foreach (int value in new[] { r[i], g[i], b[i] })
            {
                int level = Nearest(value, calibration);
                Push(data, ref bit, level >> 1);
                Push(data, ref bit, level & 1);
            }
        }

        int sumA = 0, sumB = 0;
        for (int i = 0; i < Bytes - 2; i++)
        {
            sumA = (sumA + data[i]) % 255;
            sumB = (sumB + sumA) % 255;
        }
        // A strip from an older addon is shorter: its checksum lands elsewhere, so an older strip fails here.
        if (sumA != data[Bytes - 2] || sumB != data[Bytes - 1])
            return (null, data[0] is > 0 and < Version ? StripError.WrongVersion : StripError.BadChecksum, data[0]);
        if (data[0] != Version) return (null, StripError.WrongVersion, data[0]);

        var slots = new List<Slot>();
        for (int s = 0; s < Slots; s++) slots.Add(ReadSlot(data.Slice(SlotStart + s * SlotBytes, SlotBytes)));
        var state = new StripState(
            Counter: data[1],
            Map: data[2] << 8 | data[3],
            X: (data[4] << 8 | data[5]) / 65535.0,
            Y: (data[6] << 8 | data[7]) / 65535.0,
            FacingRadians: data[8] / 256.0 * 2 * Math.PI,
            Flags: (StripFlags)data[9],
            Slots: slots);
        return (state, StripError.None, data[0]);
    }

    static Slot ReadSlot(ReadOnlySpan<byte> d)
    {
        int subject = d[0] << 8 | d[1], set = d[2];
        int first = d[3] << 8 | d[4], count = d[5] << 8 | d[6];
        bool text = first == TextInPins;
        var items = new List<(int, Pin)>();
        for (int i = 0; !text && i < PinsPerSlot && i < count; i++)
        {
            int at = PinStart + i * PinBytes;
            int color = d[at + 5] << 8 | d[at + 6];
            var pin = new Pin(
                X: (d[at] << 8 | d[at + 1]) / 65535.0,
                Y: (d[at + 2] << 8 | d[at + 3]) / 65535.0,
                Icon: d[at + 4] & 63,
                Overlay: d[at + 4] >> 6,
                R: (byte)((color >> 11) * 255 / 31),
                G: (byte)(((color >> 5) & 63) * 255 / 63),
                B: (byte)((color & 31) * 255 / 31),
                Tip: d[at + 7]);
            items.Add(((first + i) % count, pin));
        }

        // The text: 16 bytes after the tip header, or with the pins' 24 bytes before it, 40.
        int pinBytes = PinsPerSlot * PinBytes;
        var chunk = new byte[text ? pinBytes + TipChunk : TipChunk];
        if (text) d.Slice(PinStart, pinBytes).CopyTo(chunk);
        d.Slice(TipStart + 4, TipChunk).CopyTo(chunk.AsSpan(chunk.Length - TipChunk));
        var tip = new TipPacket(
            PinSet: set,
            Index: d[TipStart],
            Count: d[TipStart + 1],
            Offset: d[TipStart + 2] & ~7,
            Last: (d[TipStart + 2] & 4) != 0,
            Stamp: d[TipStart + 3],
            Chunk: chunk);
        return new Slot(new PinPacket(subject, set, text ? 0 : first, count, items), tip);
    }

    static void Push(Span<byte> data, ref int bit, int value)
    {
        if (bit >= data.Length * 8) return; // the last block carries padding bits
        if (value != 0) data[bit / 8] |= (byte)(0x80 >> (bit % 8));
        bit++;
    }

    static int Nearest(int value, ReadOnlySpan<int> levels)
    {
        int best = 0;
        for (int k = 1; k < levels.Length; k++)
            if (Math.Abs(value - levels[k]) < Math.Abs(value - levels[best])) best = k;
        return best;
    }

    static int Min(int a, int b, int c) => Math.Min(a, Math.Min(b, c));
    static int Max(int a, int b, int c) => Math.Max(a, Math.Max(b, c));
}

/// <summary>
/// Puts one map's pins back together: they arrive three per update, round and round. A set shows once every pin in
/// it has arrived; a new set (the pins changed) starts over, and the old pins stay up until it's whole.
/// </summary>
public sealed class PinCollector
{
    int set = -1, count = -1;
    Pin?[] buffer = [];
    bool shownThisSet;

    /// <summary>The pins on show and their set number; null before the first whole set.</summary>
    public (int Set, IReadOnlyList<Pin> Pins)? Shown { get; private set; }

    /// <summary>Takes one update's pins for this map. True when a whole new set has just come together.</summary>
    public bool Add(PinPacket packet)
    {
        if (packet.Set != set || packet.Count != count)
        {
            (set, count) = (packet.Set, packet.Count);
            buffer = new Pin?[count];
            shownThisSet = false;
        }
        foreach (var (index, pin) in packet.Items)
            if (index < buffer.Length) buffer[index] = pin;
        if (shownThisSet || buffer.Any(p => p == null)) return false;
        shownThisSet = true;
        Shown = (set, buffer.Select(p => p!).ToList());
        return true;
    }
}

/// <summary>
/// The pins and tips of every map the addon has sent about, each map collected on its own. Your map comes first; other
/// maps fill in over a minute or two, and stay until the addon says they've changed.
/// </summary>
public sealed class PinBoard
{
    readonly Dictionary<int, PinCollector> pins = new();
    readonly Dictionary<int, TipCollector> tips = new();

    /// <summary>Takes one slot: the map it was about, and whether that map's pins, or only its tips, just changed.</summary>
    public (int Map, bool Pins, bool Tips) Add(Slot slot)
    {
        int map = slot.Pins.Map;
        if (map == 0) return (0, false, false); // about no map: you have no position and nothing else has pins
        if (!pins.TryGetValue(map, out var pinSet)) pins[map] = pinSet = new PinCollector();
        if (!tips.TryGetValue(map, out var tipSet)) tips[map] = tipSet = new TipCollector();
        bool newPins = pinSet.Add(slot.Pins);
        bool newTip = tipSet.Add(slot.Tip, pinSet.Shown?.Set);
        return (map, newPins, newTip);
    }

    /// <summary>A map's pins on show and their set number; null until a whole set has come.</summary>
    public (int Set, IReadOnlyList<Pin> Pins)? Pins(int map) =>
        pins.TryGetValue(map, out var pinSet) ? pinSet.Shown : null;

    /// <summary>Every tip of a map's pins on show so far, null where one is still on its way.</summary>
    public IReadOnlyList<string?> Tips(int map) =>
        Pins(map) is { } shown && tips.TryGetValue(map, out var tipSet) ? tipSet.All(shown.Set) : [];

    /// <summary>A pin's tip, by its map, its set and its tip number; null while it's on its way.</summary>
    public string? Tip(int map, int set, int tip) =>
        tips.TryGetValue(map, out var tipSet) ? tipSet.Text(set, tip) : null;
}

/// <summary>
/// The tips under the mouse, one entry a title, where it first comes: two addons marking the same book, or a quest's
/// objectives, read as one, each one's lines under the title once.
/// </summary>
public static class TipGroups
{
    public static List<(string Title, List<T> Items)> ByTitle<T>(IEnumerable<(string Title, T Item)> tips) =>
        tips.GroupBy(t => t.Title).Select(g => (g.Key, g.Select(t => t.Item).Distinct().ToList())).ToList();
}

/// <summary>
/// Several maps' pins drawn on one: the game lists a flight point or a quest marker near a zone's edge on both zones,
/// and on the continent, so the same pin comes from each map. The first map's is drawn. The same pin looks the same
/// (picture, color) and lands on the same spot, a thousandth of the map drawn on; two on one map are both its own.
/// </summary>
public sealed class OnePerSpot
{
    const double Same = 0.001;
    readonly Dictionary<(int Icon, int Overlay, byte R, byte G, byte B, long X, long Y), int> taken = new();

    /// <summary>Whether a pin is drawn: false when another map's copy of it is already there.</summary>
    public bool Take(Pin pin, int map, double x, double y)
    {
        long cx = (long)Math.Floor(x / Same), cy = (long)Math.Floor(y / Same);
        for (long i = cx - 1; i <= cx + 1; i++)
            for (long j = cy - 1; j <= cy + 1; j++)
                if (taken.TryGetValue((pin.Icon, pin.Overlay, pin.R, pin.G, pin.B, i, j), out int from) && from != map)
                    return false;
        taken.TryAdd((pin.Icon, pin.Overlay, pin.R, pin.G, pin.B, cx, cy), map);
        return true;
    }
}

/// <summary>
/// Puts the tips back together: which quest each pin belongs to and how far along it is. They arrive a piece at a time,
/// changed ones first, in 8-byte steps: a tip is whole once the piece with its end and every step before it are in.
/// Tips belong to a pin set, since its pins carry their numbers, so the set on show keeps its tips while the next set's
/// arrive. A tip keeps its old text until all of its new text is in. A list that grows or shrinks under the same set
/// (pictures, explored land) keeps the tips it has; one that shrinks, or empties (the dungeon you left), drops what's
/// past its end.
/// </summary>
public sealed class TipCollector
{
    const int Step = 8;

    sealed class Arriving(int stamp)
    {
        public readonly int Stamp = stamp;
        public readonly Dictionary<int, byte[]> Steps = new();
        public int Total = int.MaxValue; // the steps up to the text's end, once the piece holding it is in
    }

    sealed class Table(int count)
    {
        public string?[] Texts = new string?[count];
        public int[] Stamps = Enumerable.Repeat(-1, count).ToArray();
        public readonly Dictionary<int, Arriving> Arriving = new();

        public void Resize(int count)
        {
            int had = Texts.Length;
            Array.Resize(ref Texts, count);
            Array.Resize(ref Stamps, count);
            for (int i = had; i < count; i++) Stamps[i] = -1;
            foreach (int gone in Arriving.Keys.Where(i => i >= count).ToList()) Arriving.Remove(gone);
        }
    }

    readonly Dictionary<int, Table> sets = new();

    /// <summary>
    /// Takes one update's tip piece; <paramref name="shownSet"/> is the pin set on show, whose tips stay. True when a
    /// tip has just come in whole, or the list shrank.
    /// </summary>
    public bool Add(TipPacket packet, int? shownSet)
    {
        foreach (var old in sets.Keys.Where(s => s != packet.PinSet && s != shownSet).ToList()) sets.Remove(old);
        sets.TryGetValue(packet.PinSet, out var table);
        bool shrank = table?.Texts.Length > packet.Count;
        if (shrank) table!.Resize(packet.Count);
        if (packet.Count == 0 || packet.Index >= packet.Count) return shrank;
        if (table == null) sets[packet.PinSet] = table = new Table(packet.Count);
        else if (table.Texts.Length != packet.Count) table.Resize(packet.Count);

        int i = packet.Index;
        if (table.Stamps[i] == packet.Stamp) return shrank; // have it
        if (!table.Arriving.TryGetValue(i, out var arriving) || arriving.Stamp != packet.Stamp)
            table.Arriving[i] = arriving = new Arriving(packet.Stamp);
        int first = packet.Offset / Step, steps = packet.Chunk.Length / Step;
        for (int k = 0; k < steps; k++) arriving.Steps[first + k] = packet.Chunk[(k * Step)..((k + 1) * Step)];
        if (packet.Last) arriving.Total = Math.Min(arriving.Total, first + steps);
        if (arriving.Total == int.MaxValue || Enumerable.Range(0, arriving.Total).Any(s => !arriving.Steps.ContainsKey(s)))
            return shrank;

        var bytes = Enumerable.Range(0, arriving.Total).SelectMany(s => arriving.Steps[s]).ToArray();
        int length = bytes.Length;
        while (length > 0 && bytes[length - 1] == 0) length--; // padded with zeros past the end
        table.Texts[i] = System.Text.Encoding.UTF8.GetString(bytes, 0, length);
        table.Stamps[i] = packet.Stamp;
        table.Arriving.Remove(i);
        return true;
    }

    /// <summary>
    /// A pin's tip in the given pin set: the quest's name, then a line break and its progress if it has any. Null while
    /// it's on its way.
    /// </summary>
    public string? Text(int set, int tip) =>
        sets.TryGetValue(set, out var table) && tip < table.Texts.Length ? table.Texts[tip] : null;

    /// <summary>Every tip of a pin set so far, null where one is still on its way.</summary>
    public IReadOnlyList<string?> All(int set) => sets.TryGetValue(set, out var table) ? table.Texts : [];
}
