using System.IO;
using SideMapApp;
using Xunit;

public class StripTests
{
    // One strip as SideMap's tests/harness.lua draws it (lua tests/harness.lua --fixture): map 1429, x 0.4321,
    // y 0.2468, facing a quarter turn, no flags, update number 1. Slot 1 is about map 1429: pin set 1 with two pins, a
    // kill objective at 48.9, 36.4 in orange (1, 0.5, 0), tip 0, and a quest giver started from an object at 48.2, 41.6,
    // tip 1, and the first 16 bytes of tip 0, "Kobold Camp Cleanup\n3/10 Kobold Vermin slain". Slots 2 to 4 carry
    // lists as text in place of pins: your level (65533), then the two pictures (65534). Slot 5 is map 1429 again,
    // text in place of pins: the rest of tip 0, from byte 16, with its end.
    const string Fixture = "255,255,255 0,0,0 255,255,255 0,0,0 0,0,0 85,85,85 170,170,170 255,255,255 0,0,170 0,0,0 0,85,0 " +
        "0,85,85 170,85,85 85,85,170 255,170,170 85,255,170 0,255,255 255,0,170 255,170,85 0,0,0 0,0,0 0,0,0 " +
        "85,85,170 85,85,85 0,0,0 85,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,170,85 255,170,255 85,170,85 0,85,170 " +
        "170,170,85 255,255,255 170,0,85 170,255,255 255,255,255 255,255,255 0,0,0 85,85,255 255,85,0 " +
        "170,255,255 85,85,255 85,0,170 255,255,0 0,0,85 255,255,255 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 " +
        "0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 170,0,0 0,0,0 0,0,0 85,0,170 255,85,170 " +
        "255,255,85 170,0,170 85,170,255 255,85,170 255,0,85 170,85,0 0,170,0 0,85,0 0,255,85 170,0,85 " +
        "85,170,255 85,85,255 0,0,0 170,0,0 85,0,0 255,85,170 255,0,85 170,85,85 85,170,0 85,255,255 " +
        "255,255,255 255,255,85 0,0,0 85,255,255 255,255,255 255,255,255 0,0,0 0,0,0 0,0,85 170,255,0 " +
        "85,170,85 85,85,255 85,170,85 170,85,85 85,170,255 0,0,170 0,0,0 255,0,85 0,0,0 0,0,0 0,0,0 0,0,0 " +
        "0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 " +
        "0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 85,0,0 85,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 " +
        "0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,255,255 255,255,255 " +
        "255,255,170 0,0,0 85,255,255 255,255,255 255,255,255 0,0,0 0,0,0 0,0,85 170,0,85 0,255,170 " +
        "170,85,170 85,170,85 170,255,0 85,170,170 85,85,170 85,255,85 170,170,0 85,255,85 0,85,170 " +
        "255,85,85 170,0,85 85,255,0 255,85,255 85,0,85 170,85,85 85,255,0 170,0,0 0,0,0 0,0,0 0,0,0 0,0,0 " +
        "0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 170,0,0 85,0,0 0,0,0 0,0,0 0,0,0 " +
        "0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 " +
        "0,0,0 0,0,0 0,0,0 0,255,255 255,255,255 255,255,170 0,0,0 85,255,255 255,255,255 255,255,255 0,0,0 " +
        "0,0,0 0,0,85 170,0,85 0,255,170 170,85,255 85,255,85 170,0,85 85,255,170 85,85,255 0,0,85 " +
        "170,255,255 85,170,170 85,85,170 255,170,85 255,85,0 0,170,255 85,85,170 255,85,85 170,0,85 " +
        "85,255,0 0,85,255 0,0,85 170,170,85 85,170,255 170,0,170 255,85,85 255,85,85 85,170,255 170,85,255 " +
        "85,0,85 255,0,170 85,170,0 85,85,170 0,255,0 0,0,85 0,0,0 170,0,0 85,0,0 0,0,0 85,170,170 " +
        "255,85,170 85,85,85 170,85,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 " +
        "0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 85,85,170 85,85,85 0,0,0 85,255,255 255,255,255 " +
        "255,255,255 0,0,0 0,0,0 0,170,85 170,255,170 85,255,85 85,85,255 0,0,0 0,170,170 0,255,0 255,0,170 " +
        "255,255,0 255,0,85 0,255,0 0,0,170 0,0,85 0,170,255 85,170,255 255,85,170 0,170,85 170,255,255 " +
        "85,170,255 0,85,170 85,0,0 170,0,0 85,85,85 170,85,170 85,85,85 255,0,170 85,170,255 85,85,170 " +
        "170,85,85 170,255,170 0,170,0 0,85,255 0,255,0 0,0,0 0,0,0 170,0,85 85,0,0 0,0,0 85,170,255 " +
        "0,85,170 0,85,85 170,170,85 85,170,255 170,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 " +
        "0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,170 85,85,0 85,85,85";

    // The same strip from the version 6 addon (91 blocks): one map an update, 16 bytes of tip text in parts.
    const string Version6 = "255,255,255 0,0,0 255,255,255 0,0,0 0,0,0 85,85,85 170,170,170 255,255,255 0,0,85 170,0,0 0,85,0 " +
        "0,85,85 170,85,85 85,85,170 255,170,170 85,255,170 0,255,255 255,0,170 255,170,85 0,0,0 0,0,0 0,0,0 " +
        "85,85,170 85,85,85 0,0,0 85,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,170,85 255,170,255 85,170,85 0,85,170 170,170,85 " +
        "255,255,255 170,0,85 170,255,255 255,255,255 255,255,255 0,0,0 85,85,255 255,85,0 170,255,255 85,85,255 " +
        "85,0,170 255,255,0 0,0,85 255,255,255 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 " +
        "0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 0,0,0 170,0,0 0,255,0 0,0,0 85,0,170 255,85,170 255,255,85 170,0,170 " +
        "85,170,255 255,85,170 255,0,85 170,85,0 0,170,0 0,85,0 0,255,85 170,0,85 85,170,255 85,85,255 0,0,0 " +
        "170,0,0 85,0,0 255,85,170 255,0,85 170,85,85 85,170,0 85,85,0 255,255,0";

    static int[][] Blocks(string text) =>
        text.Split(' ').Select(b => b.Split(',').Select(int.Parse).ToArray()).ToArray();

    // Paints each block's color over its 4x4 pixels, as the screen shows it.
    internal static byte[] Screen(int[][] blocks)
    {
        var bgra = new byte[Strip.Width * Strip.Height * 4];
        for (int i = 0; i < blocks.Length && i < Strip.Blocks; i++)
            for (int y = 0; y < Strip.Block; y++)
                for (int x = 0; x < Strip.Block; x++)
                {
                    int at = (y * Strip.Width + i * Strip.Block + x) * 4;
                    bgra[at] = (byte)blocks[i][2];
                    bgra[at + 1] = (byte)blocks[i][1];
                    bgra[at + 2] = (byte)blocks[i][0];
                    bgra[at + 3] = 255;
                }
        return bgra;
    }

    // The addon's encoder, for cases the fixture doesn't cover: the pins in slot 1, the other slots about no map.
    // Pins are (x, y, icon) at 0..1, each with tip 0.
    internal static int[][] Encode(int version = Strip.Version, int map = 1429, double x = 0.5, double y = 0.5, int facing = 0,
        int flags = 0, int subject = 1429, int set = 1, int first = 0, int count = 0,
        params (double X, double Y, int Icon)[] pins)
    {
        int ix = (int)Math.Round(x * 65535), iy = (int)Math.Round(y * 65535);
        var bytes = new List<int> { version, 1, map >> 8, map & 255, ix >> 8, ix & 255, iy >> 8, iy & 255, facing, flags,
            subject >> 8, subject & 255, set, first >> 8, first & 255, count >> 8, count & 255 };
        for (int i = 0; i < 3; i++)
        {
            if (i < pins.Length)
            {
                int px = (int)Math.Round(pins[i].X * 65535), py = (int)Math.Round(pins[i].Y * 65535);
                bytes.AddRange([px >> 8, px & 255, py >> 8, py & 255, pins[i].Icon, 0xFF, 0xFF, 0]);
            }
            else bytes.AddRange([0, 0, 0, 0, 0, 0, 0, 0]);
        }
        bytes.AddRange(Enumerable.Repeat(0, 4 + 16)); // no tips
        bytes.AddRange(Enumerable.Repeat(0, 4 * 51)); // slots 2 to 5: about no map
        int a = 0, b = 0;
        foreach (var v in bytes) { a = (a + v) % 255; b = (b + a) % 255; }
        bytes.Add(a);
        bytes.Add(b);
        var bits = bytes.SelectMany(v => Enumerable.Range(0, 8).Select(i => (v >> (7 - i)) & 1)).ToList();
        while (bits.Count < 356 * 6) bits.Add(0);
        int[] levels = [0, 85, 170, 255];
        var blocks = Blocks(Fixture).Take(8).ToList();
        for (int block = 0; block < 356; block++)
            blocks.Add(Enumerable.Range(0, 3).Select(c => levels[bits[block * 6 + c * 2] * 2 + bits[block * 6 + c * 2 + 1]]).ToArray());
        return blocks.ToArray();
    }

    [Fact]
    public void ReadsWhatTheAddonDraws()
    {
        var (state, error, _) = Strip.Decode(Screen(Blocks(Fixture)));
        Assert.Equal(StripError.None, error);
        Assert.NotNull(state);
        Assert.Equal(1429, state.Map);
        Assert.Equal(0.4321, state.X, 4);
        Assert.Equal(0.2468, state.Y, 4);
        Assert.Equal(Math.PI / 2, state.FacingRadians, 6);
        Assert.Equal(StripFlags.None, state.Flags);
        Assert.Equal(1, state.Counter);
        Assert.True(state.HasPosition);
    }

    [Fact]
    public void ReadsThePinsTheAddonDraws()
    {
        var pins = Strip.Decode(Screen(Blocks(Fixture))).State!.Slots[0].Pins;
        Assert.Equal(1429, pins.Map);
        Assert.Equal(1, pins.Set);
        Assert.Equal(2, pins.Count);
        Assert.Equal(2, pins.Items.Count);
        var byIndex = pins.Items.ToDictionary(p => p.Index, p => p.Pin);
        var giver = byIndex[0]; // pins come sorted: 48.2 before 48.9
        Assert.Equal(0.482, giver.X, 4);
        Assert.Equal(0.416, giver.Y, 4);
        Assert.Equal(6, giver.Icon);
        Assert.Equal(2, giver.Overlay);
        Assert.Equal((255, 255, 255), (giver.R, giver.G, giver.B));
        Assert.Equal(1, giver.Tip);
        var kill = byIndex[1];
        Assert.Equal(1, kill.Icon);
        Assert.Equal(0, kill.Overlay);
        Assert.Equal(255, kill.R);
        Assert.InRange((int)kill.G, 126, 130); // half, through 6 bits
        Assert.Equal(0, kill.B);
        Assert.Equal(0, kill.Tip);
    }

    [Fact]
    public void ReadsTheTipTheAddonDraws()
    {
        var tip = Strip.Decode(Screen(Blocks(Fixture))).State!.Slots[0].Tip;
        Assert.Equal((1, 0, 2, 0, false, 0), (tip.PinSet, tip.Index, tip.Count, tip.Offset, tip.Last, tip.Stamp));
        Assert.Equal("Kobold Camp Clea", System.Text.Encoding.UTF8.GetString(tip.Chunk));
    }

    [Fact]
    public void ReadsTextWhereThePinsWouldGo()
    {
        var slots = Strip.Decode(Screen(Blocks(Fixture))).State!.Slots;
        Assert.Equal(5, slots.Count);
        Assert.Equal([1429, 65533, 65534, 65534, 1429], slots.Select(s => s.Pins.Map));
        var level = slots[1];
        Assert.Empty(level.Pins.Items);
        Assert.Equal((0, 1, 0, true), (level.Tip.Index, level.Tip.Count, level.Tip.Offset, level.Tip.Last));
        Assert.Equal(40, level.Tip.Chunk.Length);
        Assert.Equal("level 1", System.Text.Encoding.UTF8.GetString(level.Tip.Chunk).TrimEnd('\0'));
        var rest = slots[4];
        Assert.Empty(rest.Pins.Items);
        Assert.Equal(2, rest.Pins.Count); // the set's count still, so the pins collected so far stay
        Assert.Equal((0, 16, true), (rest.Tip.Index, rest.Tip.Offset, rest.Tip.Last));
        Assert.Equal("nup\n3/10 Kobold Vermin slain", System.Text.Encoding.UTF8.GetString(rest.Tip.Chunk).TrimEnd('\0'));
    }

    [Fact]
    public void PutsTheFixturesTipTogetherFromBothSlots()
    {
        var board = new PinBoard();
        foreach (var slot in Strip.Decode(Screen(Blocks(Fixture))).State!.Slots) board.Add(slot);
        Assert.Equal("Kobold Camp Cleanup\n3/10 Kobold Vermin slain", board.Tip(1429, 1, 0));
        Assert.Equal(["a:flightmaster", "a:waypoint-mappin-untracked"], board.Tips(65534));
    }

    [Fact]
    public void NamesTheOlderAddonItCannotRead()
    {
        // Past the old strip's end the screen shows the game, so the checksum fails, but the version byte still reads.
        var strip = Blocks(Version6);
        var blocks = strip.Concat(Enumerable.Repeat(new[] { 40, 60, 80 }, Strip.Blocks - strip.Length)).ToArray();
        var (state, error, version) = Strip.Decode(Screen(blocks));
        Assert.Null(state);
        Assert.Equal(StripError.WrongVersion, error);
        Assert.Equal(6, version);
    }

    [Fact]
    public void ReadsWhichMapTheUpdateIsAbout()
    {
        var state = Strip.Decode(Screen(Encode(map: 1458, subject: 2482, count: 1, pins: [(0.3, 0.4, 6)]))).State!;
        Assert.Equal(1458, state.Map);
        Assert.Equal(2482, state.Slots[0].Pins.Map);
    }

    [Fact]
    public void SurvivesTheColorShiftForeverShows()
    {
        // Measured in the strip test: 85 arrives as 81, 170 as 173, odd values up to 8 off.
        int Shift(int v) => v switch { 85 => 81, 170 => 173, 0 => 6, 255 => 249, _ => v };
        var blocks = Blocks(Fixture).Select(b => b.Select(Shift).ToArray()).ToArray();
        var (state, error, _) = Strip.Decode(Screen(blocks));
        Assert.Equal(StripError.None, error);
        Assert.Equal(1429, state!.Map);
    }

    [Fact]
    public void ThrowsAwayADamagedStrip()
    {
        var blocks = Blocks(Fixture);
        blocks[12] = [255, 255, 255];
        Assert.Equal(StripError.BadChecksum, Strip.Decode(Screen(blocks)).Error);
    }

    [Fact]
    public void FindsNoStripOnAPlainScreen()
    {
        var blocks = Enumerable.Repeat(new[] { 40, 60, 80 }, Strip.Blocks).ToArray();
        Assert.Equal(StripError.NoSync, Strip.Decode(Screen(blocks)).Error);
    }

    [Fact]
    public void SaysWhichVersionItCannotRead()
    {
        var (state, error, version) = Strip.Decode(Screen(Encode(version: Strip.Version + 1)));
        Assert.Null(state);
        Assert.Equal(StripError.WrongVersion, error);
        Assert.Equal(Strip.Version + 1, version);
    }

    [Fact]
    public void ReadsFlagsAndEdges()
    {
        var (state, _, _) = Strip.Decode(Screen(Encode(map: 2521, x: 1, y: 0, facing: 255, flags: 1 | 2 | 4 | 8 | 64 | 128)));
        Assert.NotNull(state);
        Assert.Equal(1.0, state.X);
        Assert.Equal(0.0, state.Y);
        Assert.Equal(StripFlags.InCombat | StripFlags.Dead | StripFlags.InInstance | StripFlags.NoPosition | StripFlags.NoQuestie
            | StripFlags.NoOpenMap, state.Flags);
        Assert.False(state.HasPosition);
    }

    [Fact]
    public void NoFacingFlagIsReported() =>
        Assert.False(Strip.Decode(Screen(Encode(flags: 32))).State!.HasFacing);

    [Fact]
    public void PinIndexesWrapRoundTheSet()
    {
        var pins = Strip.Decode(Screen(Encode(first: 4, count: 5, pins: [(0.1, 0.1, 1), (0.2, 0.2, 2), (0.3, 0.3, 3)])))
            .State!.Slots[0].Pins;
        Assert.Equal([4, 0, 1], pins.Items.Select(p => p.Index));
    }

    [Fact]
    public void ABigMapCountsPastAByte()
    {
        var pins = Strip.Decode(Screen(Encode(first: 700, count: 702, pins: [(0.1, 0.1, 1), (0.2, 0.2, 2), (0.3, 0.3, 3)])))
            .State!.Slots[0].Pins;
        Assert.Equal(702, pins.Count);
        Assert.Equal([700, 701, 0], pins.Items.Select(p => p.Index));
    }

    [Fact]
    public void AnEmptySetCarriesNoPins() =>
        Assert.Empty(Strip.Decode(Screen(Encode(count: 0))).State!.Slots[0].Pins.Items);
}

public class PinCollectorTests
{
    static PinPacket Update(int set, int first, int count, int map = 1429, params (int Index, double X)[] pins) =>
        new(map, set, first, count, pins.Select(p => (p.Index, new Pin(p.X, 0.5, 1, 0, 255, 255, 255, 0))).ToList());

    [Fact]
    public void ShowsASetOnceEveryPinHasArrived()
    {
        var c = new PinCollector();
        Assert.False(c.Add(Update(1, 0, 5, 1429, (0, 0.0), (1, 0.1), (2, 0.2))));
        Assert.Null(c.Shown);
        Assert.True(c.Add(Update(1, 3, 5, 1429, (3, 0.3), (4, 0.4), (0, 0.0))));
        Assert.Equal(5, c.Shown!.Value.Pins.Count);
        Assert.Equal(0.4, c.Shown.Value.Pins[4].X);
    }

    [Fact]
    public void AWholeSetComingRoundAgainIsNotNews()
    {
        var c = new PinCollector();
        Assert.True(c.Add(Update(1, 0, 2, 1429, (0, 0.0), (1, 0.1))));
        Assert.False(c.Add(Update(1, 0, 2, 1429, (0, 0.0), (1, 0.1))));
    }

    [Fact]
    public void ANewSetKeepsTheOldPinsUpUntilItIsWhole()
    {
        var c = new PinCollector();
        c.Add(Update(1, 0, 1, 1429, (0, 0.9)));
        Assert.False(c.Add(Update(2, 0, 4, 1429, (0, 0.0), (1, 0.1), (2, 0.2))));
        Assert.Equal(0.9, c.Shown!.Value.Pins[0].X);
        Assert.True(c.Add(Update(2, 3, 4, 1429, (3, 0.3))));
        Assert.Equal(4, c.Shown!.Value.Pins.Count);
    }

    [Fact]
    public void AMissedUpdateIsFilledNextTimeRound()
    {
        var c = new PinCollector();
        c.Add(Update(1, 0, 6, 1429, (0, 0.0), (1, 0.1), (2, 0.2)));
        // the update carrying 3-5 was lost; round again
        c.Add(Update(1, 0, 6, 1429, (0, 0.0), (1, 0.1), (2, 0.2)));
        Assert.True(c.Add(Update(1, 3, 6, 1429, (3, 0.3), (4, 0.4), (5, 0.5))));
    }

    [Fact]
    public void AnEmptySetShowsAtOnce()
    {
        var c = new PinCollector();
        Assert.True(c.Add(Update(7, 0, 0)));
        Assert.Empty(c.Shown!.Value.Pins);
    }

    [Fact]
    public void TheShownSetCarriesItsNumber()
    {
        var c = new PinCollector();
        c.Add(Update(9, 0, 1, 1429, (0, 0.5)));
        Assert.Equal(9, c.Shown!.Value.Set);
    }
}

public class PinBoardTests
{
    static Slot About(int map, int set, double x, string? tip = null)
    {
        var chunk = new byte[16];
        if (tip != null) System.Text.Encoding.UTF8.GetBytes(tip).CopyTo(chunk, 0);
        return new Slot(new PinPacket(map, set, 0, 1, [(0, new Pin(x, 0.5, 1, 0, 255, 255, 255, 0))]),
            new TipPacket(set, 0, tip == null ? 0 : 1, 0, true, 0, chunk));
    }

    [Fact]
    public void EachMapIsCollectedOnItsOwn()
    {
        var board = new PinBoard();
        Assert.Equal((1429, true, false), board.Add(About(1429, 1, 0.1)));
        Assert.Equal((1436, true, false), board.Add(About(1436, 1, 0.2))); // same set number, another map
        Assert.Equal(0.1, board.Pins(1429)!.Value.Pins[0].X);
        Assert.Equal(0.2, board.Pins(1436)!.Value.Pins[0].X);
        Assert.Null(board.Pins(1437));
    }

    [Fact]
    public void TipsAreFoundByMapAndSet()
    {
        var board = new PinBoard();
        board.Add(About(1429, 3, 0.1));
        Assert.Equal((1429, false, true), board.Add(About(1429, 3, 0.1, "Wild Boars")));
        Assert.Equal("Wild Boars", board.Tip(1429, 3, 0));
        Assert.Null(board.Tip(1436, 3, 0));
    }

    [Fact]
    public void AListThatEmptiesSaysSo()
    {
        // The dungeon you're in: out of it, the addon sends the same set with no tips, and the window drops its map
        var board = new PinBoard();
        var name = new byte[40];
        "dungeon The Deadmines"u8.CopyTo(name);
        board.Add(new Slot(new PinPacket(65531, 7, 65535, 0, []), new TipPacket(7, 0, 1, 0, true, 0, name)));
        Assert.Equal(["dungeon The Deadmines"], board.Tips(65531));
        Assert.Equal((65531, false, true),
            board.Add(new Slot(new PinPacket(65531, 7, 65535, 0, []), new TipPacket(7, 0, 0, 0, true, 0, new byte[40]))));
        Assert.Empty(board.Tips(65531));
    }

    [Fact]
    public void AnUpdateAboutNoMapIsIgnored() =>
        Assert.Equal((0, false, false), new PinBoard().Add(About(0, 1, 0.5)));
}

public class TipCollectorTests
{
    // A tip's text split into pieces the way the addon splits it: `size` bytes each (16 in a slot with pins, 40 in
    // one without), the last holding the end and padded with zeros.
    static TipPacket[] Parts(int index, string text, int stamp = 0, int set = 1, int count = 3, int size = 16)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        int parts = Math.Max(1, (bytes.Length + size - 1) / size);
        return Enumerable.Range(0, parts).Select(part =>
        {
            var chunk = new byte[size];
            bytes.AsSpan(part * size, Math.Min(size, bytes.Length - part * size)).CopyTo(chunk);
            return new TipPacket(set, index, count, part * size, part == parts - 1, stamp, chunk);
        }).ToArray();
    }

    const string Boars = "Wild Boars\n1/10 Boar Meat"; // 25 bytes: two parts

    [Fact]
    public void ATipShowsOnceAllItsPartsAreIn()
    {
        var c = new TipCollector();
        var parts = Parts(2, Boars);
        Assert.False(c.Add(parts[1], 1)); // parts can come in any order
        Assert.Null(c.Text(1, 2));
        Assert.True(c.Add(parts[0], 1));
        Assert.Equal(Boars, c.Text(1, 2));
    }

    [Fact]
    public void ATipComingRoundAgainIsNotNews()
    {
        var c = new TipCollector();
        Assert.True(c.Add(Parts(0, "Wild Boars")[0], 1));
        Assert.False(c.Add(Parts(0, "Wild Boars")[0], 1));
    }

    [Fact]
    public void NewProgressReplacesTheOldOnceWhole()
    {
        var c = new TipCollector();
        foreach (var part in Parts(0, Boars)) c.Add(part, 1);
        var next = Parts(0, "Wild Boars\n2/10 Boar Meat", stamp: 1);
        Assert.False(c.Add(next[0], 1));
        Assert.Equal(Boars, c.Text(1, 0)); // the old text stays until the new is whole
        Assert.True(c.Add(next[1], 1));
        Assert.Equal("Wild Boars\n2/10 Boar Meat", c.Text(1, 0));
    }

    [Fact]
    public void PartsOfOldAndNewTextNeverMix()
    {
        var c = new TipCollector();
        c.Add(Parts(0, Boars, stamp: 0)[0], 1);
        Assert.False(c.Add(Parts(0, "Wild Boars\n2/10 Boar Meat", stamp: 1)[1], 1));
        Assert.Null(c.Text(1, 0));
    }

    [Fact]
    public void TheShownSetKeepsItsTipsWhileTheNextArrives()
    {
        var c = new TipCollector();
        c.Add(Parts(0, "Wild Boars", set: 1)[0], 1);
        c.Add(Parts(0, "Gnoll Hunting", set: 2)[0], 1); // set 2's pins are still arriving
        Assert.Equal("Wild Boars", c.Text(1, 0));
        Assert.Equal("Gnoll Hunting", c.Text(2, 0));
        c.Add(Parts(1, "Report to Gryan", set: 2)[0], 2); // set 2 on show now: set 1's tips go
        Assert.Null(c.Text(1, 0));
        Assert.Equal("Gnoll Hunting", c.Text(2, 0));
    }

    [Fact]
    public void ALetterSplitAcrossPartsComesOutWhole()
    {
        string text = new string('a', 15) + "é is two bytes"; // the é's first byte ends part 0, its second starts part 1
        var c = new TipCollector();
        var parts = Parts(0, text);
        c.Add(parts[0], 1);
        Assert.True(c.Add(parts[1], 1));
        Assert.Equal(text, c.Text(1, 0));
    }

    [Fact]
    public void PiecesOfFortyAndSixteenBytesFitTogether()
    {
        // A tip's first piece in a slot with pins, the rest where pins would go: they meet at an 8-byte step
        string text = "Arcanic Systems Manual\nNot collected\nZeppelin to Undercity: Tirisfal Glades";
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var c = new TipCollector();
        Assert.False(c.Add(Parts(0, text)[0], 1));
        var rest = new byte[40];
        bytes.AsSpan(16, 40).CopyTo(rest);
        Assert.False(c.Add(new TipPacket(1, 0, 3, 16, false, 0, rest), 1));
        var end = new byte[40];
        bytes.AsSpan(56).CopyTo(end);
        Assert.True(c.Add(new TipPacket(1, 0, 3, 56, true, 0, end), 1));
        Assert.Equal(text, c.Text(1, 0));
    }

    [Fact]
    public void AnEndPieceAnyLongerOnlyAddsZeros()
    {
        // The same text sent round again in 16-byte pieces: the end's piece is shorter, the text the same
        var c = new TipCollector();
        Assert.True(c.Add(Parts(0, "Wild Boars", size: 40)[0], 1));
        Assert.Equal("Wild Boars", c.Text(1, 0));
        var again = new TipCollector();
        foreach (var part in Parts(0, Boars, size: 16).Take(1)) again.Add(part, 1);
        Assert.True(again.Add(Parts(0, Boars, size: 40)[0], 1));
        Assert.Equal(Boars, again.Text(1, 0));
    }

    [Fact]
    public void AListThatGrowsKeepsTheTipsItHas()
    {
        // The pictures list under one set: a new picture on the end leaves the others in place
        var c = new TipCollector();
        c.Add(Parts(0, "q:mstone", count: 1, size: 40)[0], 1);
        Assert.False(c.Add(Parts(0, "q:mstone", count: 2, size: 40)[0], 1)); // have it still
        Assert.Equal(["q:mstone", null], c.All(1));
        Assert.True(c.Add(Parts(1, "f:133634", count: 2, size: 40)[0], 1));
        Assert.Equal(["q:mstone", "f:133634"], c.All(1));
        // and one that shrinks drops what's past its end, which is news too: a switch turned off, the dungeon you left
        Assert.True(c.Add(Parts(0, "q:mstone", count: 1, size: 40)[0], 1));
        Assert.Equal(["q:mstone"], c.All(1));
        Assert.True(c.Add(new TipPacket(1, 0, 0, 0, true, 0, new byte[40]), 1));
        Assert.Empty(c.All(1));
    }

    [Fact]
    public void NoTipsMeansNothingToShow()
    {
        var c = new TipCollector();
        Assert.False(c.Add(new TipPacket(1, 0, 0, 0, true, 0, new byte[16]), 1));
        Assert.Null(c.Text(1, 0));
    }
}

public class QuestieArtTests
{
    static readonly string Icons = @"D:\World of Warcraft\_forever_\Interface\AddOns\Questie\Icons";

    [Fact]
    public void IconNumbersNameQuestiesFiles()
    {
        Assert.Equal("slay", QuestieArt.FileFor(1));
        Assert.Equal("available", QuestieArt.FileFor(6));
        Assert.Equal("complete", QuestieArt.FileFor(8));
        Assert.Equal("chatbubblegossipicon", QuestieArt.FileFor(5));
        Assert.Null(QuestieArt.FileFor(Pin.BlizzardMarker)); // Blizzard's markers are the game's own art
        Assert.Null(QuestieArt.FileFor(Pin.BlizzardMarkerDone));
        Assert.Null(QuestieArt.FileFor(0));
    }

    [Fact]
    public void SizesFollowQuestiesScales()
    {
        Assert.Equal(16 * 1.2 * 0.6, QuestieArt.Size(6), 6);  // quest giver
        Assert.Equal(16 * 1.35 * 0.6, QuestieArt.Size(3), 6); // event
        Assert.Equal(16 * 1.0 * 0.6, QuestieArt.Size(1), 6);  // kill
    }

    [Fact]
    public void TintMultipliesLikeAVertexColor()
    {
        var px = QuestieArt.Tint([200, 200, 200, 255], System.Windows.Media.Color.FromRgb(255, 128, 0));
        Assert.Equal(new byte[] { 0, 100, 200, 255 }, px); // blue gone, green halved, red kept
    }

    // Loads Questie's real pictures when Questie is installed here.
    [Fact]
    public void LoadsQuestiesPictures()
    {
        if (!Directory.Exists(Icons)) return;
        var art = new QuestieArt(Icons);
        foreach (var icon in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 10, 11, 12, 13, 14, 15, 16, 17, Pin.Corpse })
            Assert.NotNull(art.Icon(icon, System.Windows.Media.Colors.White));
        Assert.NotNull(art.Starter(1, 6, System.Windows.Media.Colors.White));
        Assert.NotNull(art.Starter(2, 6, System.Windows.Media.Colors.White));
        Assert.Null(art.Icon(0, System.Windows.Media.Colors.White));
    }

    // Under the mouse: two addons marking the same book, and a quest's objectives, each under its title once.
    [Fact]
    public void TipsWithTheSameTitleReadAsOne()
    {
        var groups = TipGroups.ByTitle(new (string, string)[]
        {
            ("The Dalaran Digest, Vol. 23", "Not collected [ ]"),
            ("Watching the Roads", "0/8 Dalaran Watcher slain"),
            ("The Dalaran Digest, Vol. 23", "Group: Friend of the Library"),
            ("Watching the Roads", "0/8 Dalaran Wizard slain"),
            ("Watching the Roads", "0/8 Dalaran Wizard slain"), // the same tip twice: once
        });
        Assert.Equal(["The Dalaran Digest, Vol. 23", "Watching the Roads"], groups.Select(g => g.Title));
        Assert.Equal(["Not collected [ ]", "Group: Friend of the Library"], groups[0].Items);
        Assert.Equal(["0/8 Dalaran Watcher slain", "0/8 Dalaran Wizard slain"], groups[1].Items);
    }

    // The Undercity's flight point, as the game lists it on Tirisfal's map and on Silverpine's: drawn on Silverpine's
    // view they land 0.0001 apart. Once, from the first map; a different pin there, or the same one further off, stays.
    [Fact]
    public void APinTwoMapsListOnTheSameSpotIsDrawnOnce()
    {
        var flight = new Pin(0.7576, 0.035, Pin.Townsfolk + 1, 0, 255, 255, 255, 0);
        var spots = new OnePerSpot();
        Assert.True(spots.Take(flight, 1421, 0.7576, 0.0350));
        Assert.False(spots.Take(flight with { X = 0.612, Y = 0.7532 }, 1420, 0.7577, 0.0350)); // Tirisfal's copy
        Assert.True(spots.Take(flight, 1421, 0.7576, 0.0350)); // two on its own map: both its own
        Assert.True(spots.Take(flight with { R = 115, G = 115, B = 115 }, 1420, 0.7576, 0.0350)); // not learned: another
        Assert.True(spots.Take(flight with { Icon = Pin.BlizzardMarker }, 1420, 0.7576, 0.0350)); // a quest marker
        Assert.True(spots.Take(flight, 1420, 0.7676, 0.0350)); // a hundredth of the map off
    }
}
