using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace SideMapApp;

/// <summary>
/// The docks, zeppelin towers, trams and portals from EllesmereUI's Map Markers
/// (EllesmereUIForeverEssentials_MapTravelData.lua): placed on Forever's maps by hand, checked in game, so better
/// than the game's tables where they differ (the Mulgore tower to Zephras Isle), and with the tram and Stormwind's
/// portal, which the tables don't have. Read, not run: only its transports table, entry by entry.
/// </summary>
public static partial class EllesmereTravel
{
    /// <summary>The file, under the AddOns folder.</summary>
    public const string File = @"EllesmereUIForeverEssentials\EllesmereUIForeverEssentials_MapTravelData.lua";

    /// <summary>The transports in Ellesmere's data, as docks; empty when the file isn't there or has none.</summary>
    public static List<Dock> Docks(string addOnsFolder, MapTree tree)
    {
        var path = Path.Combine(addOnsFolder, File);
        return System.IO.File.Exists(path) ? Parse(System.IO.File.ReadAllText(path), tree) : [];
    }

    public static List<Dock> Parse(string lua, MapTree tree)
    {
        var docks = new List<Dock>();
        int start = lua.IndexOf("transports = {", StringComparison.Ordinal);
        int end = start < 0 ? -1 : lua.IndexOf("exits = {", start, StringComparison.Ordinal);
        if (start < 0 || end < 0) return docks;
        foreach (Match zone in ZoneEntry().Matches(lua[start..end]))
        {
            int map = int.Parse(zone.Groups[1].Value);
            foreach (Match dock in Transport().Matches(zone.Groups[2].Value))
            {
                double x = double.Parse(dock.Groups[1].Value, CultureInfo.InvariantCulture) / 100;
                double y = double.Parse(dock.Groups[2].Value, CultureInfo.InvariantCulture) / 100;
                string kind = dock.Groups[3].Value;
                int to = int.Parse(dock.Groups[4].Value);
                string name = $"{char.ToUpperInvariant(kind[0])}{kind[1..]} to {tree[to]?.Name ?? "map " + to}";
                docks.Add(new Dock(map, x, y, kind, name, to));
            }
        }
        return docks;
    }

    /// <summary>A zone's exit: where the road leaves it, and the zone it leads to.</summary>
    public sealed record Exit(int Map, double X, double Y, int To);

    /// <summary>Everything Ellesmere's data gives, read from the installed file; empty where it isn't there.</summary>
    public static (List<Dock> Docks, List<Exit> Exits, List<Entrance> Entrances) Read(string addOnsFolder, MapTree tree,
        IReadOnlyList<Instance> catalog)
    {
        var path = Path.Combine(addOnsFolder, File);
        if (!System.IO.File.Exists(path)) return ([], [], []);
        var lua = System.IO.File.ReadAllText(path);
        return (Parse(lua, tree), Exits(lua), Entrances(lua, catalog));
    }

    // The text of one of the data's tables, from its name to the next's.
    static string Block(string lua, string name, string next)
    {
        int start = lua.IndexOf(name + " = {", StringComparison.Ordinal);
        if (start < 0) return "";
        int end = lua.IndexOf(next + " = {", start, StringComparison.Ordinal);
        return end < 0 ? lua[start..] : lua[start..end];
    }

    // Exits Ellesmere has in the wrong place, by zone and where the road leads, at the spot found in game: the road
    // between Un'Goro and Tanaris leaves Un'Goro at 71.5, 77, not in the cliffs at 79.5, 49.5, and Tanaris at 27.1,
    // 57.5, not 31.7, 28.5.
    static readonly Dictionary<(int Map, int To), (double X, double Y)> Moved = new()
    {
        [(1449, 1446)] = (0.715, 0.77),
        [(1446, 1449)] = (0.271, 0.575),
    };

    public static List<Exit> Exits(string lua)
    {
        var exits = new List<Exit>();
        foreach (Match zone in ZoneEntry().Matches(Block(lua, "exits", "instances")))
            foreach (Match exit in ExitEntry().Matches(zone.Groups[2].Value))
            {
                int map = int.Parse(zone.Groups[1].Value), to = int.Parse(exit.Groups[3].Value);
                var (x, y) = Moved.TryGetValue((map, to), out var at) ? at
                    : (Number(exit.Groups[1]) / 100, Number(exit.Groups[2]) / 100);
                exits.Add(new Exit(map, x, y, to));
            }
        return exits;
    }

    /// <summary>
    /// The dungeon doors Ellesmere places, named from the game's instances by map ID. A door named for a wing ("North"
    /// at Dire Maul) is that wing's alone; a door naming its wings stands for all of them; any other name says which
    /// door it is ("Back Entrance"). An ID the game doesn't name is left out.
    /// </summary>
    public static List<Entrance> Entrances(string lua, IReadOnlyList<Instance> catalog)
    {
        var entrances = new List<Entrance>();
        foreach (Match zone in ZoneEntry().Matches(Block(lua, "instances", "~none~")))
            foreach (Match door in InstanceEntry().Matches(zone.Groups[2].Value))
            {
                int id = int.Parse(door.Groups[3].Value);
                string label = door.Groups[5].Value;
                var instances = catalog.Where(c => c.Id == id).ToList();
                var wing = instances.Where(c => label != "" && c.Name.EndsWith(" - " + label)).ToList();
                if (wing.Count > 0) (instances, label) = (wing, "");
                else if (label.Contains(", ")) label = ""; // the wings it lists: all of them, through this door
                if (instances.Count == 0) continue;
                entrances.Add(new Entrance(int.Parse(zone.Groups[1].Value), Number(door.Groups[1]) / 100,
                    Number(door.Groups[2]) / 100, instances, label));
            }
        return entrances;
    }

    /// <summary>
    /// Ellesmere's doors, and the tables' for the instances it doesn't place (raids, Forever's newest): an entrance
    /// whose instances Ellesmere places loses them, and goes when none is left. One left at one of Ellesmere's doors
    /// (Molten Core at Blackrock Spire's) joins that door rather than stacking a second pin on it.
    /// </summary>
    public static List<Entrance> Merge(List<Entrance> ellesmere, List<Entrance> tables)
    {
        if (ellesmere.Count == 0) return tables;
        var placed = ellesmere.SelectMany(e => e.Instances).Select(i => i.Name).ToHashSet();
        var merged = new List<Entrance>(ellesmere);
        foreach (var e in tables)
        {
            var left = e.Instances.Where(i => !placed.Contains(i.Name)).ToList();
            if (left.Count == 0) continue;
            int at = merged.FindIndex(d => d.Map == e.Map && Math.Abs(d.X - e.X) < 0.02 && Math.Abs(d.Y - e.Y) < 0.02);
            if (at >= 0) merged[at] = merged[at] with { Instances = [.. merged[at].Instances, .. left] };
            else merged.Add(e with { Instances = left });
        }
        return merged;
    }

    static double Number(Group group) => double.Parse(group.Value, CultureInfo.InvariantCulture);

    // {12.5,25.5,1413}
    [GeneratedRegex(@"\{\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*(\d+)\s*\}")]
    private static partial Regex ExitEntry();

    // {20.0,30.0,43} or {40.0,50.0,70,nil,"Main Entrance"}
    [GeneratedRegex(@"\{\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*(\d+)\s*(?:,\s*(true|false|nil)\s*)?(?:,\s*""([^""]*)""\s*)?\}")]
    private static partial Regex InstanceEntry();

    // [1411] = { {10.1,20.2,"zeppelin",1420,1001}, ... },
    [GeneratedRegex(@"\[(\d+)\]\s*=\s*\{((?:\s*\{[^{}]*\}\s*,?)*)\s*\}", RegexOptions.Singleline)]
    private static partial Regex ZoneEntry();

    // {10.1,20.2,"zeppelin",1420,1001}
    [GeneratedRegex(@"\{\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*""([a-z]+)""\s*,\s*(\d+)\s*,\s*\d+\s*\}")]
    private static partial Regex Transport();
}
