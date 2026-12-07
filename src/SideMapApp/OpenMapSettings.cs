using System.IO;

namespace SideMapApp;

/// <summary>
/// Your OpenMap settings that change how its map looks, from its saved variables (OpenMapDB.worldmap), with OpenMap's
/// own defaults (WorldMap.lua, Close.lua) for any it hasn't saved. The game writes them when you log out or /reload.
/// The minimap's: whether it shows close up at all, how strong (Mix), the most it ever shows (Deep), the zoom it mixes
/// in from (From; 1: the whole world), over the major cities' own maps, and in the gaps between zones. Underground: the
/// caves and dungeon entrances surfacing as you zoom onto them.
/// </summary>
public sealed record OpenMapSettings(bool Chart, double Desaturate, string Unexplored, bool Minimap = true,
    double MinimapMix = 0.45, double MinimapDeep = 0.85, double MinimapFrom = 20, bool CityMinimap = true, bool GapMinimap = false,
    bool Underground = true)
{
    /// <summary>OpenMap's defaults: no sea chart, a tenth of the colour out, unexplored areas shown as they are.</summary>
    public static readonly OpenMapSettings Defaults = new(false, 0.1, "show");

    /// <summary>
    /// The settings in WTF\Account\*\SavedVariables\OpenMap.lua under the game's folder (the newest file, with
    /// several accounts); the defaults when there's none.
    /// </summary>
    public static OpenMapSettings Read(string gamePath)
    {
        var accounts = Path.Combine(gamePath, "_forever_", "WTF", "Account");
        if (!Directory.Exists(accounts)) return Defaults;
        var newest = Directory.GetDirectories(accounts)
            .Select(a => new FileInfo(Path.Combine(a, "SavedVariables", "OpenMap.lua")))
            .Where(f => f.Exists)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();
        return newest == null ? Defaults : Parse(File.ReadAllText(newest.FullName));
    }

    /// <summary>The settings in the text of OpenMap's saved variables file.</summary>
    public static OpenMapSettings Parse(string lua)
    {
        if (LuaData.Read(lua, "OpenMapDB")?["worldmap"] is not LuaTable map) return Defaults;
        var d = Defaults;
        return new OpenMapSettings(
            map["chart"] as bool? ?? d.Chart,
            map["desaturate"] as double? ?? d.Desaturate,
            map["unexplored"] as string ?? d.Unexplored,
            map["minimap"] as bool? ?? d.Minimap,
            map["minimapMix"] as double? ?? d.MinimapMix,
            map["minimapDeep"] as double? ?? d.MinimapDeep,
            map["minimapFrom"] as double? ?? d.MinimapFrom,
            map["cityMinimap"] as bool? ?? d.CityMinimap,
            map["gapMinimap"] as bool? ?? d.GapMinimap,
            map["underground"] as bool? ?? d.Underground);
    }
}
