using System.Globalization;
using System.Windows;

namespace SideMapApp;

/// <summary>
/// The dungeon you're in, as ForeverDungeonJournal maps it (the game has no dungeon maps on Forever), from the addon's
/// list: its floors, each the game's old dungeon tiles or one picture of the journal's, cropped, with the journal's
/// patches over it; its bosses, with their portraits, and entrance; the floor the journal's map last showed, to open on.
/// Places are shares of the floor, which is 3:2. It comes off the screen, so a game file is only ever under
/// Interface\WorldMap and a picture only under Interface\AddOns (a boss's under Interface\Icons too), each named as
/// HandyPicture.Trusted allows; anything else is left out.
/// </summary>
public sealed record DungeonMap(string Name, int Start, IReadOnlyList<DungeonFloor> Floors, IReadOnlyList<DungeonMark> Bosses,
    DungeonMark? Entrance)
{
    public const double Width = 1002, Height = 668; // a floor, as the old maps show the first 1002 by 668 of their tiles
    const int MostFloors = 12, TileSide = 256, TileColumns = 4, Tiles = 12;
    const string WorldMap = @"Interface\WorldMap\", AddOns = @"Interface\AddOns\", Icons = @"Interface\Icons\";

    /// <summary>The map the addon's list describes; null out of a dungeon, or while the list is still coming.</summary>
    public static DungeonMap? Read(IReadOnlyList<string?> tips)
    {
        if (tips.Count == 0 || tips.Contains(null)) return null;
        string? name = null;
        int start = 1, count = 0;
        var tiles = new Dictionary<int, string>();
        var pictures = new Dictionary<int, (string Path, double Right, double Bottom)>();
        var patches = new Dictionary<int, List<DungeonPatch>>();
        var bosses = new List<DungeonMark>();
        DungeonMark? entrance = null;
        foreach (var tip in tips)
        {
            var f = tip!.Split(' ');
            switch (f[0])
            {
                case "dungeon" when f.Length > 1:
                    name = tip["dungeon ".Length..];
                    break;
                case "start" when f.Length == 2 && int.TryParse(f[1], out int first):
                    start = first;
                    break;
                case "floor" when f.Length >= 4 && Floor(f[1]) is int n:
                    count = Math.Max(count, n);
                    if (f is [_, _, "tiles", var stem] && Under(WorldMap, stem)) tiles[n] = stem;
                    else if (f is [_, _, "picture", var r, var b, var path] && Share(r) is double right
                             && Share(b) is double bottom && Under(AddOns, path))
                        pictures[n] = (path, right, bottom);
                    break;
                case "patch" when f.Length == 8 && Floor(f[1]) is int n && Share(f[2]) is double x0 && Share(f[3]) is double y0
                                  && Share(f[4]) is double x1 && Share(f[5]) is double y1 && Share(f[6]) is double alpha
                                  && Under(AddOns, f[7]):
                    if (!patches.TryGetValue(n, out var list)) patches[n] = list = [];
                    list.Add(new DungeonPatch(f[7], x0, y0, x1, y1, alpha));
                    break;
                case "boss" when f.Length >= 6 && Floor(f[1]) is int n && Share(f[2]) is double x && Share(f[3]) is double y:
                    bosses.Add(new DungeonMark(n, x, y, string.Join(' ', f[5..]),
                        Under(AddOns, f[4]) || Under(Icons, f[4]) ? f[4] : null)); // ("-": none)
                    break;
                case "entrance" when f.Length == 4 && Floor(f[1]) is int n && Share(f[2]) is double x && Share(f[3]) is double y:
                    entrance = new DungeonMark(n, x, y, "Entrance");
                    break;
            }
        }
        if (name == null || count == 0) return null;
        var floors = Enumerable.Range(1, count).Select(n =>
        {
            var picture = pictures.TryGetValue(n, out var p) ? p : default;
            bool drawn = tiles.ContainsKey(n) || picture.Path != null;
            return new DungeonFloor(tiles.GetValueOrDefault(n), picture.Path, picture.Path != null ? picture.Right : 1,
                picture.Path != null ? picture.Bottom : 1, drawn ? patches.GetValueOrDefault(n) ?? [] : []); // (patches go on art)
        }).ToList();
        return new DungeonMap(name, Math.Clamp(start, 1, count), floors, bosses.Where(b => b.Floor <= count).ToList(),
            entrance is { } door && door.Floor <= count ? door : null);
    }

    /// <summary>
    /// A floor's pictures as the journal lays them, in the floor's 1002 by 668: the tiles 4 by 3 at 256 a side (the
    /// last column and row cut off by the floor's edge), or its picture cropped and stretched over it; its patches on top.
    /// A reference is "g:" for a game file, "file:" for one in an addon's folder.
    /// </summary>
    public static List<DungeonPiece> Layout(DungeonFloor floor)
    {
        var pieces = new List<DungeonPiece>();
        var whole = new Rect(0, 0, 1, 1);
        if (floor.Tiles != null)
            for (int i = 0; i < Tiles; i++)
                pieces.Add(new DungeonPiece("g:" + floor.Tiles + (i + 1),
                    new Rect(i % TileColumns * TileSide, i / TileColumns * TileSide, TileSide, TileSide), whole, 1));
        else if (floor.Picture != null)
            pieces.Add(new DungeonPiece("file:" + floor.Picture, new Rect(0, 0, Width, Height),
                new Rect(0, 0, floor.Right, floor.Bottom), 1));
        foreach (var p in floor.Patches)
            pieces.Add(new DungeonPiece("file:" + p.Picture,
                new Rect(p.X0 * Width, p.Y0 * Height, Math.Max(0, p.X1 - p.X0) * Width, Math.Max(0, p.Y1 - p.Y0) * Height), whole, p.Alpha));
        return pieces;
    }

    static int? Floor(string text) => int.TryParse(text, out int n) && n is >= 1 and <= MostFloors ? n : null;

    static double? Share(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v is >= 0 and <= 1 ? v : null;

    static bool Under(string folder, string path) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && HandyPicture.Trusted(path);
}

/// <summary>A floor: the stem of the game's tiles for it ("..._" then 1 to 12), or a picture with its crop; patches.</summary>
public sealed record DungeonFloor(string? Tiles, string? Picture, double Right, double Bottom, IReadOnlyList<DungeonPatch> Patches);

/// <summary>One of the journal's pictures over a floor's art, at shares of the floor, maybe see-through.</summary>
public sealed record DungeonPatch(string Picture, double X0, double Y0, double X1, double Y1, double Alpha);

/// <summary>A boss, or the entrance: its floor, its place on it, its name; a boss's portrait, as a file path.</summary>
public sealed record DungeonMark(int Floor, double X, double Y, string Name, string? Picture = null);

/// <summary>A picture laid on a floor: what it is, where in the floor's 1002 by 668, its crop (shares of it), alpha.</summary>
public sealed record DungeonPiece(string Reference, Rect Place, Rect Crop, double Alpha);
