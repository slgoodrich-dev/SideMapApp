namespace SideMapApp;

/// <summary>
/// The maps and how they nest: Azeroth holds the continents, a continent its zones. Each map that the game places on
/// its parent has a Rect there, which moves points up and down between them.
/// </summary>
public sealed class MapTree(IEnumerable<MapEntry> entries)
{
    readonly Dictionary<int, MapEntry> maps = entries.ToDictionary(m => m.Id);

    public MapEntry? this[int id] => maps.GetValueOrDefault(id);

    /// <summary>The maps directly under this one, by name.</summary>
    public IEnumerable<MapEntry> Children(int id) =>
        maps.Values.Where(m => m.Parent == id && m.Id != id).OrderBy(m => m.Name, StringComparer.CurrentCulture);

    /// <summary>The way down to this map from the top: Azeroth, the continent, then the map itself.</summary>
    public IReadOnlyList<MapEntry> Trail(int id)
    {
        var trail = new List<MapEntry>();
        for (var map = this[id]; map != null && trail.Count < 10; map = this[map.Parent]) trail.Insert(0, map);
        return trail;
    }

    /// <summary>
    /// A point on one map (0 to 1) as the same spot on a map that holds it, through each map's place on its parent.
    /// Null when the second doesn't hold the first, or a step on the way has no place.
    /// </summary>
    public (double X, double Y)? Lift(int from, int to, double x, double y)
    {
        for (int map = from, steps = 0; map != to; steps++)
        {
            if (steps > 10 || this[map] is not { Rect: { } rect } entry) return null;
            (x, y) = (rect.Left + x * (rect.Right - rect.Left), rect.Top + y * (rect.Bottom - rect.Top));
            map = entry.Parent;
        }
        return (x, y);
    }

    /// <summary>
    /// A point on one map as the same spot on another, up through the maps that hold the first and down into the
    /// second: a dungeon in Thousand Needles, at the Barrens' edge, onto the Barrens' map. Null when they share no
    /// map but the world, or a step has no place: the continents' boxes on Azeroth's map overlap (each holds sea), so
    /// a spot in Kalimdor would land in the Eastern Kingdoms' western sea.
    /// </summary>
    public (double X, double Y)? Convert(int from, int to, double x, double y)
    {
        if (from == to) return (x, y);
        var trail = Trail(to);
        for (int i = trail.Count - 1; i >= 0; i--)
        {
            if (Lift(from, trail[i].Id, x, y) is not { } at) continue;
            if (trail[i].Type == 1 && i < trail.Count - 1) return null; // down from the world into another continent

            for (int k = i + 1; k < trail.Count; k++)
            {
                if (trail[k].Rect is not { } rect) return null;
                at = Into(rect, at.X, at.Y);
            }
            return at;
        }
        return null;
    }

    /// <summary>A point on a parent map as the same spot on a child placed at this rect.</summary>
    public static (double X, double Y) Into(MapRect rect, double x, double y) =>
        ((x - rect.Left) / (rect.Right - rect.Left), (y - rect.Top) / (rect.Bottom - rect.Top));

    /// <summary>A rect on a child placed at <paramref name="outer"/>, as a rect on the parent.</summary>
    public static MapRect Within(MapRect outer, MapRect inner)
    {
        double w = outer.Right - outer.Left, h = outer.Bottom - outer.Top;
        return new MapRect(outer.Left + inner.Left * w, outer.Top + inner.Top * h,
            outer.Left + inner.Right * w, outer.Top + inner.Bottom * h);
    }

    /// <summary>This map and every map under it that it places, however deep: the maps whose pins it shows.</summary>
    public IEnumerable<int> Inside(int id)
    {
        yield return id;
        foreach (var child in Children(id).Where(c => c.Rect != null))
            foreach (int deeper in Inside(child.Id))
                yield return deeper;
    }

    /// <summary>
    /// The child of this map under a point, to hover and click: one whose land is there, or whose box is when it has
    /// no land outline of its own or under it (a city). Of several, the smallest (a city over its zone). Null over sea,
    /// or on a map with no children placed on it. <paramref name="land"/> says whether a map's own outline covers a
    /// point on it; null when it has none.
    /// </summary>
    public MapEntry? ChildAt(int id, double x, double y, Func<MapEntry, double, double, bool?> land) =>
        Children(id)
            .Where(c => c.Rect is { } rect && Covers(c, Into(rect, x, y), land))
            .OrderBy(c => Area(c.Rect!))
            .FirstOrDefault();

    /// <summary>
    /// The smallest map placed on this one whose land is under a point (its box, for a map with no land outline: a
    /// city), at least <paramref name="width"/> of this map wide, and that <paramref name="allow"/> lets through: the
    /// map a zoom hands over to. Null when none is.
    /// </summary>
    public MapEntry? Holder(int id, double x, double y, double width, Func<MapEntry, double, double, bool?> land,
        Func<MapEntry, bool>? allow = null) =>
        Children(id)
            .Where(c => c.Rect is { } rect && rect.Right - rect.Left >= width - 1e-9 && (allow?.Invoke(c) ?? true)
                && Covers(c, Into(rect, x, y), land))
            .OrderBy(c => Area(c.Rect!))
            .FirstOrDefault();

    /// <summary>
    /// The map a click at a point of this one opens, and where that map sits in this one's coordinates (to light it
    /// up). On a continent or Azeroth: the child under the point, as <see cref="ChildAt"/>. On a zone: a neighbouring
    /// zone whose land shows at its edge, or a city inside it, found on the continent they share. Null on the zone's
    /// own land, at sea, or where nothing is placed.
    /// </summary>
    public (MapEntry Map, MapRect Box)? Target(int id, double x, double y, Func<MapEntry, double, double, bool?> land)
    {
        if (ChildAt(id, x, y, land) is { Rect: { } rect } child) return (child, rect);
        if (this[id] is not { Type: 3, Rect: { } own } zone || this[zone.Parent] is not { Type: 2 }) return null;
        var (cx, cy) = (own.Left + x * (own.Right - own.Left), own.Top + y * (own.Bottom - own.Top));
        if (ChildAt(zone.Parent, cx, cy, land) is not { Rect: { } at } other || other.Id == id) return null;
        double w = own.Right - own.Left, h = own.Bottom - own.Top;
        return (other, new MapRect((at.Left - own.Left) / w, (at.Top - own.Top) / h,
            (at.Right - own.Left) / w, (at.Bottom - own.Top) / h));
    }

    bool Covers(MapEntry map, (double X, double Y) at, Func<MapEntry, double, double, bool?> land)
    {
        if (at.X < 0 || at.Y < 0 || at.X > 1 || at.Y > 1) return false;
        if (land(map, at.X, at.Y) is bool onLand) return onLand;
        var placed = Children(map.Id).Where(c => c.Rect != null).ToList();
        if (placed.Count == 0) return true;
        return placed.Any(c => Covers(c, Into(c.Rect!, at.X, at.Y), land));
    }

    /// <summary>
    /// What to light up for a map placed at <paramref name="box"/>: its own land outline, or else its children's (a
    /// continent on Azeroth), or else its box. Each piece is the map whose Mask to draw, or whose box to fill when it
    /// has none, and where it goes.
    /// </summary>
    public IEnumerable<(MapEntry Map, MapRect Box)> Outline(MapEntry map, MapRect box)
    {
        var placed = Children(map.Id).Where(c => c.Rect != null).ToList();
        if (map.Mask != null || placed.Count == 0)
        {
            yield return (map, box);
            yield break;
        }
        foreach (var child in placed)
            foreach (var piece in Outline(child, Within(box, child.Rect!)))
                yield return piece;
    }

    static double Area(MapRect r) => (r.Right - r.Left) * (r.Bottom - r.Top);
}
