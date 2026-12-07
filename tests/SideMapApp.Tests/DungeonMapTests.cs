using System.Windows;
using SideMapApp;
using Xunit;

// The dungeon you're in, as the addon sends ForeverDungeonJournal's map of it (SideMap's tests/harness.lua sends these).
public class DungeonMapTests
{
    const string Patch = @"Interface\AddOns\ForeverDungeonJournal\Media\MapPatches\TheDeadmines1_s1";
    const string Picture = @"Interface\AddOns\ForeverDungeonJournal\Media\Maps\TheDeadmines2";
    const string Portrait = @"Interface\AddOns\ForeverDungeonJournal\Media\Portraits\7314";

    static readonly string[] Deadmines =
    [
        "dungeon The Deadmines",
        "start 2",
        @"floor 1 tiles Interface\WorldMap\TheDeadmines\TheDeadmines1_",
        "patch 1 0.3313 0.5898 0.3653 0.6407 1.00 " + Patch,
        "floor 2 picture 0.9785 0.6523 " + Picture,
        "boss 1 0.4300 0.5000 " + Portrait + " Rhahk'Zor",
        "boss 2 0.6000 0.2000 - Edwin VanCleef",
        "entrance 1 0.3531 0.1604",
    ];

    [Fact]
    public void ReadsTheJournalsMap()
    {
        var map = DungeonMap.Read(Deadmines)!;
        Assert.Equal("The Deadmines", map.Name);
        Assert.Equal(2, map.Start);
        Assert.Equal(2, map.Floors.Count);
        Assert.Equal(@"Interface\WorldMap\TheDeadmines\TheDeadmines1_", map.Floors[0].Tiles);
        Assert.Equal(new DungeonPatch(Patch, 0.3313, 0.5898, 0.3653, 0.6407, 1), Assert.Single(map.Floors[0].Patches));
        Assert.Equal((Picture, 0.9785, 0.6523), (map.Floors[1].Picture, map.Floors[1].Right, map.Floors[1].Bottom));
        Assert.Equal([new DungeonMark(1, 0.43, 0.5, "Rhahk'Zor", Portrait), new DungeonMark(2, 0.6, 0.2, "Edwin VanCleef")], map.Bosses);
        Assert.Equal(new DungeonMark(1, 0.3531, 0.1604, "Entrance"), map.Entrance);
    }

    [Fact]
    public void NoneOutOfADungeonOrWhileTheListComes()
    {
        Assert.Null(DungeonMap.Read([]));
        Assert.Null(DungeonMap.Read(["dungeon The Deadmines", null, @"floor 1 tiles Interface\WorldMap\TheDeadmines\TheDeadmines1_"]));
        Assert.Null(DungeonMap.Read(["dungeon The Deadmines", "start 1"])); // no floor
    }

    // Off the screen, anything could be drawn: game files only under Interface\WorldMap, pictures only under
    // Interface\AddOns (and a boss's under Interface\Icons too), names of letters, digits, _, -, \ and /, places on
    // the map. The rest is left out: a boss's picture, the boss drawn without it.
    [Fact]
    public void LeavesOutWhatItDoesntTrust()
    {
        var map = DungeonMap.Read([
            "dungeon The Deadmines",
            "start 9",
            @"floor 1 tiles Interface\AddOns\Evil\Evil1_",
            @"floor 2 tiles Interface\WorldMap\..\..\Evil_",
            @"floor 3 picture 0.9 0.6 C:\Windows\evil",
            @"floor 4 picture 0.9 0.6 Interface\WorldMap\TheDeadmines\TheDeadmines1_1",
            "patch 1 0.3 0.5 1.5 0.6 1.00 " + Patch,
            @"patch 1 0.3 0.5 0.4 0.6 1.00 Interface\AddOns\..\..\evil",
            "floor 99 picture 0.9 0.6 " + Picture,
            "boss 1 1.2 0.5 - Nowhere",
            @"boss 1 0.5 0.5 C:\Windows\evil Somebody",
            @"boss 1 0.5 0.5 Interface\Icons\Spell_Fire_Elemental_Totem Magmatus",
            "floor 5 picture 0.9 0.6 " + Picture,
        ])!;
        Assert.Equal(5, map.Floors.Count); // the 99th isn't one
        Assert.All(map.Floors.Take(4), f => Assert.True(f.Tiles == null && f.Picture == null && f.Patches.Count == 0));
        Assert.Equal(Picture, map.Floors[4].Picture);
        Assert.Equal([new DungeonMark(1, 0.5, 0.5, "Somebody"),
            new DungeonMark(1, 0.5, 0.5, "Magmatus", @"Interface\Icons\Spell_Fire_Elemental_Totem")], map.Bosses);
        Assert.Equal(5, map.Start); // the last floor there is
    }

    // A floor as the journal draws it, in its 1002 by 668: the old maps' 4 by 3 tiles of 256, or its picture cropped,
    // and the patches over either.
    [Fact]
    public void LaysAFloorOutAsTheJournalDoes()
    {
        var map = DungeonMap.Read(Deadmines)!;
        var tiles = DungeonMap.Layout(map.Floors[0]);
        Assert.Equal(13, tiles.Count);
        Assert.Equal((@"g:Interface\WorldMap\TheDeadmines\TheDeadmines1_6", new Rect(256, 256, 256, 256)), (tiles[5].Reference, tiles[5].Place));
        var patch = tiles[12];
        Assert.Equal("file:" + Patch, patch.Reference);
        Assert.Equal(0.3313 * 1002, patch.Place.X, 6);
        Assert.Equal((0.6407 - 0.5898) * 668, patch.Place.Height, 6);
        var whole = Assert.Single(DungeonMap.Layout(map.Floors[1]));
        Assert.Equal(("file:" + Picture, new Rect(0, 0, 1002, 668), new Rect(0, 0, 0.9785, 0.6523)), (whole.Reference, whole.Place, whole.Crop));
    }
}
