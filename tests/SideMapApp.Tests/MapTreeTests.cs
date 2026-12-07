using SideMapApp;
using Xunit;

public class MapTreeTests
{
    // A small world: Azeroth holds Kalimdor, which holds Durotar, Orgrimmar inside it, and the Barrens. Zephras Isle is under
    // Azeroth but not placed on it, as in the game.
    static readonly MapTree Tree = new(
    [
        new MapEntry(947, "Azeroth", 0, 1, "a", 1002, 668),
        new MapEntry(1414, "Kalimdor", 947, 2, "k", 1002, 668, new MapRect(0.0, 0.0, 0.5, 1.0)),
        new MapEntry(1411, "Durotar", 1414, 3, "d", 1002, 668, new MapRect(0.5, 0.4, 0.7, 0.6), "mask-d.png"),
        new MapEntry(1454, "Orgrimmar", 1414, 3, "o", 1002, 668, new MapRect(0.62, 0.42, 0.66, 0.46)),
        new MapEntry(1413, "The Barrens", 1414, 3, "b", 1002, 668, new MapRect(0.4, 0.4, 0.65, 0.7), "mask-b.png"),
        new MapEntry(2521, "Zephras Isle", 947, 3, "z", 1002, 668),
    ]);

    // Durotar's land is its right half; the Barrens' is its left half.
    static bool? Land(MapEntry map, double x, double y) => map.Id switch
    {
        1411 => x >= 0.5,
        1413 => x < 0.5,
        _ => null,
    };

    [Fact]
    public void TheTrailRunsFromTheTopDown() =>
        Assert.Equal(["Azeroth", "Kalimdor", "Durotar"], Tree.Trail(1411).Select(m => m.Name));

    [Fact]
    public void ChildrenComeByName() =>
        Assert.Equal(["Durotar", "Orgrimmar", "The Barrens"], Tree.Children(1414).Select(m => m.Name));

    [Fact]
    public void APointOnAZoneLiftsOntoItsContinent()
    {
        var at = Tree.Lift(1411, 1414, 0.5, 0.5)!.Value;
        Assert.Equal(0.6, at.X, 9);
        Assert.Equal(0.5, at.Y, 9);
    }

    [Fact]
    public void APointLiftsTwoStepsOntoAzeroth()
    {
        var at = Tree.Lift(1411, 947, 0.5, 0.5)!.Value;
        Assert.Equal(0.3, at.X, 9);
        Assert.Equal(0.5, at.Y, 9);
    }

    [Fact]
    public void APointStaysPutOnItsOwnMap() => Assert.Equal((0.25, 0.75), Tree.Lift(1411, 1411, 0.25, 0.75)!.Value);

    [Fact]
    public void AMapWithNoPlaceDoesNotLift()
    {
        Assert.Null(Tree.Lift(2521, 947, 0.5, 0.5)); // Zephras Isle has no place on Azeroth
        Assert.Null(Tree.Lift(1414, 1411, 0.5, 0.5)); // a continent isn't inside its zone
    }

    [Fact]
    public void AContinentShowsThePinsOfEverythingPlacedOnIt() =>
        Assert.Equal([1414, 1411, 1454, 1413], Tree.Inside(1414).ToList());

    [Fact]
    public void AzerothTakesInZonesThroughTheirContinent()
    {
        var inside = Tree.Inside(947).ToList();
        Assert.Contains(1411, inside);
        Assert.DoesNotContain(2521, inside); // not placed, so its pins have nowhere to go
    }

    [Fact]
    public void PointingFindsTheZoneWhoseLandIsThere()
    {
        Assert.Equal("Durotar", Tree.ChildAt(1414, 0.62, 0.55, Land)?.Name); // in the Barrens' box too, on Durotar's land
        Assert.Equal("The Barrens", Tree.ChildAt(1414, 0.45, 0.55, Land)?.Name);
    }

    [Fact]
    public void ACityWinsOverTheZoneAroundIt() =>
        Assert.Equal("Orgrimmar", Tree.ChildAt(1414, 0.64, 0.44, Land)?.Name); // on Durotar's land too

    [Fact]
    public void SeaIsNoZone() => Assert.Null(Tree.ChildAt(1414, 0.9, 0.9, Land));

    [Fact]
    public void OnAzerothAContinentIsPointedAtThroughItsZonesLand()
    {
        Assert.Equal("Kalimdor", Tree.ChildAt(947, 0.32, 0.5, Land)?.Name);  // Durotar's land, lifted
        Assert.Null(Tree.ChildAt(947, 0.1, 0.1, Land));                       // inside Kalimdor's box, but sea
    }

    [Fact]
    public void AContinentLightsUpAsItsZones()
    {
        var kalimdor = Tree[1414]!;
        var pieces = Tree.Outline(kalimdor, kalimdor.Rect!).ToList();
        Assert.Equal(["Durotar", "Orgrimmar", "The Barrens"], pieces.Select(p => p.Map.Name));
        var durotar = pieces[0].Box;
        Assert.Equal(0.25, durotar.Left, 9);
        Assert.Equal(0.35, durotar.Right, 9);
    }

    [Fact]
    public void OnAZoneTheNeighbourAtItsEdgeOpens()
    {
        var (map, box) = Tree.Target(1411, 0.1, 0.5, Land)!.Value; // Durotar's west edge: the Barrens' land
        Assert.Equal("The Barrens", map.Name);
        Assert.Equal(-0.5, box.Left, 9);  // the Barrens, in Durotar's coordinates
        Assert.Equal(1.5, box.Bottom, 9);
    }

    [Fact]
    public void OnAZoneItsOwnLandOpensNothing() => Assert.Null(Tree.Target(1411, 0.9, 0.5, Land));

    [Fact]
    public void OnAZoneTheCityInsideItOpens() =>
        Assert.Equal("Orgrimmar", Tree.Target(1411, 0.7, 0.2, Land)?.Map.Name);

    [Fact]
    public void OnAContinentTheTargetIsTheChild() =>
        Assert.Equal("Durotar", Tree.Target(1414, 0.62, 0.55, Land)?.Map.Name);

    [Fact]
    public void AMapWithNoPlaceHasNoNeighbours() => Assert.Null(Tree.Target(2521, 0.5, 0.5, Land));

    [Fact]
    public void AZoneLightsUpAsItsOwnLand()
    {
        var durotar = Tree[1411]!;
        Assert.Equal([durotar], Tree.Outline(durotar, durotar.Rect!).Select(p => p.Map));
    }
}

public class AssignmentTests
{
    // Durotar and Kalimdor as the game's UiMapAssignment table has them in build 1.60.1.71037.
    static readonly Assignment Durotar = new(1, -1716.6666, -7249.9995, 1808.3333, -1962.4999, 0, 0, 1, 1);
    static readonly Assignment Kalimdor = new(1, -11733.3, -19733.21, 12799.9, 17066.6, 0, 0, 1, 1);

    [Fact]
    public void DurotarSitsEastOfMiddleOnKalimdor()
    {
        var rect = Assignment.RectOn([Durotar], [Kalimdor])!;
        Assert.Equal(0.517, rect.Left, 3);
        Assert.Equal(0.661, rect.Right, 3);
        Assert.Equal(0.448, rect.Top, 3);
        Assert.Equal(0.592, rect.Bottom, 3);
    }

    [Fact]
    public void MapsOfDifferentWorldsHaveNoPlace() =>
        Assert.Null(Assignment.RectOn([Durotar with { MapId = 2991 }], [Kalimdor]));

    [Fact]
    public void WorldAndMapPointsGoBothWays()
    {
        var (x, y) = Kalimdor.ToWorld(0.3, 0.7);
        var (u, v) = Kalimdor.ToMap(x, y);
        Assert.Equal(0.3, u, 9);
        Assert.Equal(0.7, v, 9);
    }
}

public class LandTests
{
    [Fact]
    public void CoverKeepsTheStrongerAlpha()
    {
        var mask = new byte[] { 0, 200 };
        Pixels.Cover(mask, 2, 1, [0, 0, 0, 100, 0, 0, 0, 100], 2, 1, 0, 0);
        Assert.Equal(new byte[] { 100, 200 }, mask);
    }

    [Fact]
    public void HalvingKeepsTheStrongestOfFour()
    {
        var (half, w, h) = Pixels.Halve([0, 0, 0, 0, 9, 0, 0, 0, 0], 3, 3);
        Assert.Equal((2, 2), (w, h));
        Assert.Equal(new byte[] { 9, 0, 0, 0 }, half);
    }

    [Fact]
    public void GrowingSpreadsLandOutward()
    {
        var mask = new byte[25];
        mask[12] = 255; // the middle of a 5x5
        var grown = Pixels.Grow(mask, 5, 5, 1);
        Assert.Equal(255, grown[6]);  // one up and left
        Assert.Equal(0, grown[0]);    // two away
    }
}
