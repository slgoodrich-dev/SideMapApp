namespace SideMapApp;

/// <summary>
/// Things on the map that the game's own tables place, so the app draws them without the addon: dungeon and raid
/// entrances, and the docks of the boats, zeppelins and airships. Built once per game build with the maps.
/// </summary>
public sealed record Places(List<Entrance> Entrances, List<Dock> Docks, List<Instance>? Catalog = null)
{
    public static readonly Places None = new([], [], []);
}

/// <summary>
/// An entrance on a map (0 to 1), the instances through it (Blackrock Mountain has five), and which door it is when
/// an instance has more than one ("Back Entrance").
/// </summary>
public sealed record Entrance(int Map, double X, double Y, List<Instance> Instances, string Door = "");

/// <summary>An instance (a wing counts as one), its levels from the Group Finder, and its map ID (0 when unknown).</summary>
public sealed record Instance(string Name, bool Raid, int MinLevel, int MaxLevel, int Id = 0);

/// <summary>
/// A dock or tower on a map: "boat", "zeppelin" or "airship", the route that calls there, and the map it sails to
/// (0 when that isn't known).
/// </summary>
public sealed record Dock(int Map, double X, double Y, string Kind, string Route, int To = 0);

/// <summary>
/// Works the places out from the game's tables, the way OpenMap's tools/map-data/build.py does (MIT, OpenMap
/// contributors): entrances are where the Map table sends a ghost back to, levels the Group Finder's; transports are
/// the flight paths of "Transport, ..." nodes, stopping where they wait. Forever's own dungeons and transports aren't
/// named in the tables, so they come from OpenMap's lists, placed by its maintainers in game.
/// </summary>
public static class PlacesBuilder
{
    /// <summary>One row of the Map table that's an instance: where its ghost returns, on which world.</summary>
    public sealed record MapRow(int Id, string Name, bool Raid, int CorpseWorld, double CorpseX, double CorpseY);

    /// <summary>One Group Finder activity: the instance (Map ID), raid or dungeon, its name and levels.</summary>
    public sealed record Activity(int Map, bool Raid, string Name, int MinLevel, int MaxLevel);

    /// <summary>One point of a flight path: its path, place in it, world, position, and how long it waits there.</summary>
    public sealed record PathPoint(int Path, int Index, int World, double X, double Y, double Z, int Delay);

    /// <summary>A map's stretch of one world, from UiMapAssignment, and the map's type (2 continent, 3 zone or city).</summary>
    public sealed record Stretch(int Map, int Type, Assignment Assignment);

    // The dungeons that are wings with one door between them, as the Group Finder names each wing.
    static readonly Dictionary<string, string[]> Wings = new()
    {
        ["Blackrock Spire"] = ["Lower Blackrock Spire", "Upper Blackrock Spire"],
        ["Dire Maul"] = ["Dire Maul - East", "Dire Maul - West", "Dire Maul - North"],
        ["Scarlet Monastery"] = ["Scarlet Monastery - Graveyard", "Scarlet Monastery - Library",
            "Scarlet Monastery - Armory", "Scarlet Monastery - Cathedral"],
    };

    // The finder's names that differ from the Map table's.
    static readonly Dictionary<string, string> FinderNames = new()
    {
        ["Stormwind Stockades"] = "Stormwind Stockade", ["Zul'Farak"] = "Zul'Farrak", ["Onyxia"] = "Onyxia's Lair",
        ["Hall of Thanes"] = "The Hall of Thanes", ["Ahn'Qiraj Ruins"] = "Ruins of Ahn'Qiraj",
        ["The Shaper's Terrace"] = "Shaper's Terrace",
    };

    // Forever's own dungeons: where players find them, on a zone's map (0 to 100), from OpenMap's ENTRANCES.
    static readonly (string Name, int Map, double X, double Y)[] ForeverEntrances =
    [
        ("City of Dalaran", 1416, 8.5, 59.3),           // Alterac Mountains
        ("The Drowned City", 1434, 21.3, 27.8),         // Stranglethorn Vale
        ("Excavation Site: Wetlands", 1437, 47.8, 56.2),
        ("The Hall of Thanes", 1455, 27.7, 47.9),       // Ironforge
        ("Ruins of Lordaeron", 1458, 72.5, 11.4),       // Undercity
        ("Krol'dok Stronghold", 2548, 37.5, 37.3),      // Riverglades
        ("Alcaz Prison", 1445, 75.3, 14.1),             // Dustwallow Marsh
        ("Blackmaw Hold", 1447, 38.6, 33.2),            // Azshara
        ("Shaper's Terrace", 1449, 48.1, 6.1),          // Un'Goro Crater
    ];

    // Forever's own transports: their flight paths have no "Transport, ..." node, so they're named by path ID, after
    // the places at their docks (OpenMap's FOREVER_SAILINGS).
    static readonly Dictionary<int, string> ForeverSailings = new()
    {
        [11391] = "Steamwheedle Port - Powderfuse Port",
        [11167] = "Menethil - Southshore - Auberdine",
        [11616] = "Stormwind - Auberdine",
        [11398] = "Alterac Mountains - Zephras Isle",
        [11457] = "Mulgore - Zephras Isle",
    };

    const double SameDock = 60;      // yards: stops this close are one dock
    const double SameEntrance = 250; // yards: entrances this close share a pin (Blackrock Mountain)

    /// <summary>
    /// Where a world point shows, and the point on that map. Zones' boxes overlap, so the box alone often names a
    /// neighbour: a city whose box holds the point comes first (cities have no land outline, and their boxes are
    /// tight), then the zone whose land is at the point, then the smallest box. <paramref name="land"/> says whether
    /// a map's land is at (or right by) a point on it; null for a map with no outline. Null when no map holds it.
    /// </summary>
    public static (int Map, double X, double Y)? Locate(IEnumerable<Stretch> stretches, int world, double x, double y,
        int type, Func<int, double, double, bool?>? land = null)
    {
        var holders = stretches
            .Where(s => s.Type == type && s.Assignment.MapId == world && s.Assignment.MinX <= x && x <= s.Assignment.MaxX
                && s.Assignment.MinY <= y && y <= s.Assignment.MaxY)
            .OrderBy(s => (s.Assignment.MaxX - s.Assignment.MinX) * (s.Assignment.MaxY - s.Assignment.MinY))
            .Select(s => (Stretch: s, At: s.Assignment.ToMap(x, y)))
            .ToList();
        if (holders.Count == 0) return null;
        var best = holders[0];
        if (land != null)
        {
            var onLand = holders.Select(h => (h.Stretch, h.At, Land: land(h.Stretch.Map, h.At.U, h.At.V))).ToList();
            var pick = onLand.FirstOrDefault(h => h.Land == null);           // a city
            if (pick.Stretch == null) pick = onLand.FirstOrDefault(h => h.Land == true);
            if (pick.Stretch != null) best = (pick.Stretch, pick.At);
        }
        return (best.Stretch.Map, best.At.U, best.At.V);
    }

    /// <summary>
    /// Every instance the game names, by map ID, with its levels: the Map table's instances (wings apart) and the Group
    /// Finder's (Forever's newer ones the Map table doesn't have yet). For naming entrances given by ID.
    /// </summary>
    public static List<Instance> Catalog(IEnumerable<(int Id, string Name, bool Raid)> instanceMaps,
        IEnumerable<Activity> activities)
    {
        var finder = activities.Select(a => a with { Name = FinderName(a.Name) }).ToList();
        var catalog = new List<Instance>();
        foreach (var (id, mapName, raid) in instanceMaps.Where(m => !m.Name.StartsWith('<') && !m.Name.Contains("Test")))
            foreach (var name in Wings.GetValueOrDefault(FinderName(mapName), [FinderName(mapName)]))
            {
                var rows = finder.Where(a => a.Map == id && a.Raid == raid).ToList();
                var named = rows.Where(a => a.Name == name).ToList();
                var use = named.Count > 0 ? named : rows;
                catalog.Add(new Instance(name, raid, use.Count > 0 ? use.Min(a => a.MinLevel) : 0,
                    use.Count > 0 ? use.Max(a => a.MaxLevel) : 0, id));
            }
        foreach (var group in finder.Where(a => catalog.All(c => c.Id != a.Map)).GroupBy(a => (a.Map, a.Raid)))
        {
            var first = group.First();
            catalog.Add(new Instance(first.Name, first.Raid, group.Min(a => a.MinLevel), group.Max(a => a.MaxLevel), first.Map));
        }
        return catalog;
    }

    public static List<Entrance> Entrances(IEnumerable<MapRow> maps, IEnumerable<Activity> activities,
        IReadOnlyList<Stretch> stretches, Func<int, double, double, bool?>? land = null)
    {
        var finder = activities.Select(a => a with { Name = FinderName(a.Name) }).ToList();
        (int, int) Levels(int mapId, string name, bool raid)
        {
            var rows = finder.Where(a => a.Map == mapId && a.Raid == raid).ToList();
            var named = finder.Where(a => a.Name == name && a.Raid == raid).ToList();
            var use = named.Count > 0 ? named : rows;
            return use.Count > 0 ? (use.Min(a => a.MinLevel), use.Max(a => a.MaxLevel)) : (0, 0);
        }

        // (world, x, y) in yards, or a zone spot; and the instances there
        var found = new List<(int World, double X, double Y, (int Map, double X, double Y)? Spot, Instance Instance)>();
        foreach (var m in maps.Where(m => !m.Name.StartsWith('<') && !m.Name.Contains("Test") && (m.CorpseX, m.CorpseY) != (0, 0)))
            foreach (var name in Wings.GetValueOrDefault(m.Name, [m.Name]))
            {
                var (lo, hi) = Levels(m.Id, name, m.Raid);
                found.Add((m.CorpseWorld, m.CorpseX, m.CorpseY, null, new Instance(name, m.Raid, lo, hi, m.Id)));
            }
        foreach (var (name, map, x, y) in ForeverEntrances)
        {
            var (lo, hi) = Levels(-1, name, false);
            int id = finder.FirstOrDefault(a => a.Name == name)?.Map ?? 0;
            found.Add((-1, 0, 0, (map, x / 100, y / 100), new Instance(name, false, lo, hi, id)));
        }

        var entrances = new List<(int World, double X, double Y, Entrance Entrance)>();
        foreach (var f in found)
        {
            var group = entrances.FirstOrDefault(e => e.World == f.World && f.Spot == null
                && Math.Sqrt((e.X - f.X) * (e.X - f.X) + (e.Y - f.Y) * (e.Y - f.Y)) < SameEntrance);
            if (group.Entrance != null)
            {
                group.Entrance.Instances.Add(f.Instance);
                continue;
            }
            var at = f.Spot ?? Locate(stretches, f.World, f.X, f.Y, 3, land);
            if (at is { } spot) entrances.Add((f.World, f.X, f.Y, new Entrance(spot.Map, spot.X, spot.Y, [f.Instance])));
        }
        return entrances.Select(e => e.Entrance).ToList();
    }

    static string FinderName(string name)
    {
        // "Dire Maul (East)" is the Map table's "Dire Maul - East"
        var wing = System.Text.RegularExpressions.Regex.Replace(name, @" \((.+)\)$", " - $1");
        return FinderNames.GetValueOrDefault(wing, wing);
    }

    public static List<Dock> Transports(IReadOnlyDictionary<int, string> nodeNames,
        IEnumerable<(int Id, int From, int To)> paths, IEnumerable<PathPoint> points, IReadOnlyList<Stretch> stretches,
        Func<int, double, double, bool?>? land = null)
    {
        var byPath = points.GroupBy(p => p.Path).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Index).ToList());
        var found = new List<(string Kind, string Name, List<(int World, double X, double Y)> Stops)>();
        foreach (var (id, from, to) in paths)
        {
            if (!byPath.TryGetValue(id, out var path)) continue;
            var waits = path.Where(p => p.Delay != 0).ToList();
            string? node = nodeNames.GetValueOrDefault(from) ?? nodeNames.GetValueOrDefault(to);
            string kind, name;
            if (node != null && node.StartsWith("Transport"))
            {
                name = node.Split(',', 2) is [_, var rest] ? rest.Trim() : node;
                kind = name.Contains("Zepplin") || name.Contains("Orgrimmar") ? "zeppelin" : "boat";
            }
            else if (ForeverSailings.TryGetValue(id, out var forever))
            {
                name = forever;
                kind = waits.All(p => Math.Abs(p.Z) < 5) ? "boat" : "airship"; // an airship docks high up
            }
            else continue;

            var stops = new List<(int World, double X, double Y)>();
            foreach (var w in waits)
                if (!stops.Any(s => s.World == w.World && Math.Sqrt((s.X - w.X) * (s.X - w.X) + (s.Y - w.Y) * (s.Y - w.Y)) < SameDock))
                    stops.Add((w.World, w.X, w.Y));
            found.Add((kind, name, stops));
        }
        // A route whose stops are all another's, and fewer, is that ship before it called at more (Menethil -
        // Auberdine, still in the tables, is now Menethil - Southshore - Auberdine).
        static (int, long, long) Key((int World, double X, double Y) s) => (s.World, (long)Math.Round(s.X / SameDock), (long)Math.Round(s.Y / SameDock));
        found = found.Where(f => !found.Any(o => o.Stops.Count > f.Stops.Count
            && f.Stops.Select(Key).All(k => o.Stops.Select(Key).Contains(k)))).ToList();

        var docks = new List<Dock>();
        foreach (var (kind, name, stops) in found)
            foreach (var (world, x, y) in stops)
                if (Locate(stretches, world, x, y, 3, land) is { } at) docks.Add(new Dock(at.Map, at.X, at.Y, kind, name));
        return docks;
    }
}
