using System.IO;
using SideMapApp;
using Xunit;
using static SideMapApp.PlacesBuilder;

public class PlacesTests
{
    // Two zones of world 1 whose boxes overlap (as the game's do), a city inside their overlap, and the continent.
    // Yards: x runs north, y west; each zone's map is its box.
    static readonly List<Stretch> World =
    [
        new(10, 3, new Assignment(1, 0, 0, 10000, 10000, 0, 0, 1, 1)),     // a zone: x 0-10000, y 0-10000
        new(20, 3, new Assignment(1, 5000, 0, 12000, 10000, 0, 0, 1, 1)),  // its neighbour, smaller, overlapping at x 5000-10000
        new(30, 3, new Assignment(1, 6000, 4000, 7000, 5000, 0, 0, 1, 1)), // a city in the overlap
        new(99, 2, new Assignment(1, 0, 0, 20000, 10000, 0, 0, 1, 1)),     // the continent
    ];

    // Zone 10's land is the south of its map (v > 0.4: x below 6000); zone 20's the north (v < 0.5: x above 8500).
    // The city has no outline. (On a map v runs south: v = (maxX - x) / (maxX - minX).)
    static bool? Land(int map, double u, double v) => map switch { 10 => v > 0.4, 20 => v < 0.5, _ => null };

    [Fact]
    public void TheSmallestBoxWinsWithoutLand() =>
        Assert.Equal(20, Locate(World, 1, 8000, 2000, 3)!.Value.Map);

    [Fact]
    public void LandBeatsTheSmallerBox()
    {
        Assert.Equal(20, Locate(World, 1, 9000, 2000, 3, Land)!.Value.Map); // zone 20's land (north)
        Assert.Equal(10, Locate(World, 1, 5500, 2000, 3, Land)!.Value.Map); // in both boxes: zone 10's land, not 20's
    }

    [Fact]
    public void WithLandNowhereTheSmallestBoxStill() =>
        Assert.Equal(20, Locate(World, 1, 7000, 2000, 3, Land)!.Value.Map); // zone 10 v 0.3, zone 20 v 0.71: neither

    [Fact]
    public void ACityHoldingThePointComesFirst() =>
        Assert.Equal(30, Locate(World, 1, 6500, 4500, 3, Land)!.Value.Map);

    [Fact]
    public void TheContinentIsFoundByItsType()
    {
        var at = Locate(World, 1, 10000, 5000, 2)!.Value;
        Assert.Equal((99, 0.5, 0.5), (at.Map, at.X, at.Y));
    }

    [Fact]
    public void NoMapHoldsAPointOffTheWorld() => Assert.Null(Locate(World, 2, 10, 10, 3));

    [Fact]
    public void EntrancesTakeTheirLevelsAndShareADoorWhenClose()
    {
        var maps = new List<MapRow>
        {
            new(43, "Wailing Caverns", false, 1, 3000, 2000),
            new(229, "Blackrock Spire", false, 1, 9000, 8000),
            new(409, "Molten Core", true, 1, 9050, 8100),      // a hundred yards off: the same mountain
            new(999, "<unused> Test", false, 1, 1000, 1000),
        };
        var activities = new List<Activity>
        {
            new(43, false, "Wailing Caverns", 15, 24),
            new(229, false, "Lower Blackrock Spire", 55, 60),
            new(229, false, "Upper Blackrock Spire", 59, 60),
            new(409, true, "Molten Core", 60, 60),
        };
        var found = Entrances(maps, activities, World, Land);
        var caverns = found.Single(e => e.Instances[0].Name == "Wailing Caverns");
        Assert.Equal((15, 24), (caverns.Instances[0].MinLevel, caverns.Instances[0].MaxLevel));
        var mountain = found.Single(e => e.Instances.Any(i => i.Name == "Molten Core"));
        Assert.Equal(["Lower Blackrock Spire", "Upper Blackrock Spire", "Molten Core"], mountain.Instances.Select(i => i.Name));
        Assert.Equal(59, mountain.Instances[1].MinLevel);
        Assert.DoesNotContain(found, e => e.Instances.Any(i => i.Name.StartsWith('<')));
        Assert.Contains(found, e => e.Instances[0].Name == "Krol'dok Stronghold" && e.Map == 2548); // Forever's own
    }

    [Fact]
    public void ATransportStopsWhereItWaits()
    {
        var nodes = new Dictionary<int, string> { [34] = "Transport, Booty Bay - Ratchet" };
        var points = new List<PathPoint>
        {
            new(1, 0, 1, 3000, 2000, 0, 30), // docked
            new(1, 1, 1, 3000, 3000, 0, 0),
            new(1, 2, 1, 3000, 4000, 0, 0),
            new(1, 3, 1, 3000, 5000, 0, 30), // docked
        };
        var docks = Transports(nodes, [(1, 34, 0)], points, World, Land);
        Assert.Equal(2, docks.Count);
        Assert.All(docks, d => Assert.Equal(("boat", "Booty Bay - Ratchet"), (d.Kind, d.Route)));
    }

    [Fact]
    public void AnOldRouteInsideANewerOneIsDropped()
    {
        var nodes = new Dictionary<int, string> { [1] = "Transport, Menethil - Auberdine", [2] = "Transport, Menethil - Southshore - Auberdine" };
        var points = new List<PathPoint>
        {
            new(1, 0, 1, 1000, 1000, 0, 30), new(1, 1, 1, 3000, 3000, 0, 30),
            new(2, 0, 1, 1000, 1000, 0, 30), new(2, 1, 1, 2000, 2000, 0, 30), new(2, 2, 1, 3000, 3000, 0, 30),
        };
        var docks = Transports(nodes, [(1, 1, 0), (2, 2, 0)], points, World, Land);
        Assert.Equal(3, docks.Count);
        Assert.All(docks, d => Assert.Equal("Menethil - Southshore - Auberdine", d.Route));
    }
}

public class EllesmereTravelTests
{
    static readonly MapTree Tree = new(
    [
        new MapEntry(1413, "The Barrens", 1414, 3, "b", 1002, 668),
        new MapEntry(1434, "Stranglethorn Vale", 1415, 3, "s", 1002, 668),
        new MapEntry(1420, "Tirisfal Glades", 1415, 3, "t", 1002, 668),
        new MapEntry(1411, "Durotar", 1414, 3, "d", 1002, 668),
    ]);

    // The shape of EllesmereUI's MapTravelData.lua, with made-up places (its data stays out of this repo): an entry
    // may run over two lines.
    const string Sample = """
        return {
            transports = {
                [1411] = { {10.1,20.2,"zeppelin",1420,1001}, {10.3,20.4,"zeppelin",1434,1002} },         -- Durotar
                [1413] = { {30.5,40.6,"boat",1434,1003} },                                                -- The Barrens
                [1434] = { {50.1,60.2,"boat",1413,1004}, {50.3,60.4,"zeppelin",1411,1005},
                           {50.5,60.6,"zeppelin",1420,1006} },                                          -- Stranglethorn Vale
            },
            exits = {
                [1411] = { {12.5,25.5,1413}, {15.5,5.5,1454} },
            },
        }
        """;

    [Fact]
    public void ReadsEveryTransportAndWhereItGoes()
    {
        var docks = EllesmereTravel.Parse(Sample, Tree);
        Assert.Equal(6, docks.Count); // not the exits
        var barrens = docks.Single(d => d.Map == 1413);
        Assert.Equal((0.305, 0.406, "boat", "Boat to Stranglethorn Vale"), (barrens.X, barrens.Y, barrens.Kind, barrens.Route));
        Assert.Equal(3, docks.Count(d => d.Map == 1434)); // over two lines
    }

    [Fact]
    public void NothingToReadIsNoDocks() => Assert.Empty(EllesmereTravel.Parse("return {}", Tree));

    [Fact]
    public void ReadsTheExitsAndWhereTheyLead()
    {
        var exits = EllesmereTravel.Exits(Sample);
        Assert.Equal(2, exits.Count);
        Assert.Equal((1411, 1413), (exits[0].Map, exits[0].To));
        Assert.Equal(0.125, exits[0].X, 9);
        Assert.Equal(0.255, exits[0].Y, 9);
    }

    [Fact]
    public void TheRoadBetweenUngoroAndTanarisIsWhereItIsInGame()
    {
        var exits = EllesmereTravel.Exits("""
            exits = {
                [1446] = { {51.0,21.0,1441}, {31.7,28.5,1449} },
                [1449] = { {79.5,49.5,1446}, {29.0,22.5,1451} },
            },
            instances = {
            """);
        var ungoro = exits.Single(e => e.Map == 1449 && e.To == 1446);
        var tanaris = exits.Single(e => e.Map == 1446 && e.To == 1449);
        var silithus = exits.Single(e => e.Map == 1449 && e.To == 1451);
        Assert.Equal((0.715, 0.77), (ungoro.X, ungoro.Y));
        Assert.Equal((0.271, 0.575), (tanaris.X, tanaris.Y));
        Assert.Equal(0.29, silithus.X, 9); // the rest as Ellesmere has them
        Assert.Equal(0.225, silithus.Y, 9);
    }

    static readonly List<Instance> Catalog =
    [
        new("Uldaman", false, 41, 51, 70),
        new("Dire Maul - East", false, 54, 60, 429), new("Dire Maul - West", false, 56, 60, 429),
        new("Dire Maul - North", false, 56, 60, 429),
        new("Scarlet Monastery - Graveyard", false, 30, 38, 189), new("Scarlet Monastery - Library", false, 33, 41, 189),
    ];

    const string Doors = """
        instances = {
            [1418] = { {10.0,20.0,70,nil,"Main Entrance"}, {30.0,40.0,70,nil,"Back Entrance"} },  -- Badlands
            [1420] = { {50.0,60.0,189,nil,"Graveyard, Library"} },
            [1444] = { {70.0,80.0,429,nil,"North"}, {75.0,85.0,429,nil,"East"} },
            [1453] = { {90.0,10.0,9999} },
        },
        """;

    [Fact]
    public void DoorsAreNamedFromTheGamesInstances()
    {
        var doors = EllesmereTravel.Entrances(Doors, Catalog);
        Assert.Equal(5, doors.Count); // an ID the game doesn't name is left out
        Assert.Equal("Back Entrance", doors[1].Door);
        Assert.Equal("Uldaman", Assert.Single(doors[1].Instances).Name);
        Assert.Equal(2, doors[2].Instances.Count);     // a door naming its wings stands for them all ...
        Assert.Equal("", doors[2].Door);
        Assert.Equal("Dire Maul - North", Assert.Single(doors[3].Instances).Name); // ... a wing's door for it alone
    }

    [Fact]
    public void TheTablesFillInWhatEllesmereLeavesOut()
    {
        var ellesmere = new List<Entrance> { new(1427, 0.4, 0.9, [new("Lower Blackrock Spire", false, 55, 60, 229)]) };
        var tables = new List<Entrance>
        {
            new(1427, 0.4, 0.9, [new("Lower Blackrock Spire", false, 55, 60, 229), new("Molten Core", true, 60, 60, 409)]),
            new(1445, 0.529, 0.777, [new("Onyxia's Lair", true, 60, 60, 249)]),
        };
        var merged = EllesmereTravel.Merge(ellesmere, tables);
        Assert.Equal(2, merged.Count);
        Assert.Equal(["Lower Blackrock Spire", "Molten Core"], merged[0].Instances.Select(i => i.Name)); // joined the door
        Assert.Equal("Onyxia's Lair", merged[1].Instances[0].Name);
    }

    // The real file, where EllesmereUI is installed here.
    [Fact]
    public void ReadsTheInstalledFile()
    {
        const string addOns = @"D:\World of Warcraft\_forever_\Interface\AddOns";
        if (!File.Exists(Path.Combine(addOns, EllesmereTravel.File))) return;
        var docks = EllesmereTravel.Docks(addOns, Tree);
        Assert.Contains(docks, d => d.Map == 1412 && d.Kind == "zeppelin");   // Mulgore's tower to Zephras Isle
        Assert.Contains(docks, d => d.Kind == "tram");
        Assert.Contains(docks, d => d.Kind == "portal");
    }
}

public class ConvertTests
{
    static readonly MapTree Tree = new(
    [
        new MapEntry(1414, "Kalimdor", 947, 2, "k", 1002, 668),
        new MapEntry(1411, "Durotar", 1414, 3, "d", 1002, 668, new MapRect(0.5, 0.4, 0.7, 0.6)),
        new MapEntry(1413, "The Barrens", 1414, 3, "b", 1002, 668, new MapRect(0.4, 0.4, 0.6, 0.7)),
    ]);

    [Fact]
    public void APointGoesAcrossToTheNeighboursMap()
    {
        var at = Tree.Convert(1411, 1413, 0.25, 0.5)!.Value; // Kalimdor 0.55, 0.5
        Assert.Equal(0.75, at.X, 9);
        Assert.Equal(1 / 3.0, at.Y, 9);
    }

    [Fact]
    public void UpAndDownStillWork()
    {
        Assert.Equal((0.6, 0.5), Tree.Convert(1411, 1414, 0.5, 0.5)!.Value);
        var down = Tree.Convert(1414, 1411, 0.6, 0.5)!.Value;
        Assert.Equal(0.5, down.X, 9);
    }
}
