using System.IO;
using SideMapApp;
using Xunit;

public class LuaDataTests
{
    // The shapes OpenMap's data files use: comments with numbers and braces in them, keyed and listed parts, nesting.
    const string Chart = """
        -- The sea chart { not data }
        local _, ns = ...

        ns.MapChart = {
        	size = 3840,
        	continents = { [1414] = { 913, 1479, 2168, 2315 }, [1415] = { 1760, 1503, 2949, 2295 } },   -- his pictures
        	seaTint = { 0.944, 0.961, 1, 0.35 },
        	layouts = {
        		{ 0.35,
        			{ 1, 1949, 0, 2822.4, 1 },
        			{ 1, -340, 2, 795.1, 0.55 },
        		},
        	},
        	--[[ a long
        	comment ]]
        	on = true, name = "Santiago's \"sea\"", gone = nil,
        }
        """;

    [Fact]
    public void ReadsNumbersStringsBooleansAndNestedTables()
    {
        var chart = LuaData.Read(Chart, "ns.MapChart")!;
        Assert.Equal(3840, chart.Num("size"));
        Assert.Equal([913, 1479, 2168, 2315], chart.Table("continents").Table(1414).Nums());
        Assert.Equal(0.35, chart.Table("seaTint").Num(4));
        var row = (LuaTable)chart.Table("layouts").List[0]!;
        Assert.Equal(0.35, row.Num(1));
        Assert.Equal([1, -340, 2, 795.1, 0.55], ((LuaTable)row.List[2]!).Nums());
        Assert.Equal(true, chart["on"]);
        Assert.Equal("Santiago's \"sea\"", chart["name"]);
        Assert.Null(chart["gone"]);
    }

    [Fact]
    public void FindsOnlyTheTableNamed()
    {
        const string two = "ns.MapChartOld = { 1 }\nns.MapChart = { 2 }";
        Assert.Equal([2], LuaData.Read(two, "ns.MapChart")!.Nums());
        Assert.Null(LuaData.Read(two, "ns.MapGaps"));
    }

    [Fact]
    public void RunsNothing()
    {
        Assert.Throws<InvalidDataException>(() => LuaData.Read("ns.MapChart = { size = GetSize() }", "ns.MapChart"));
        Assert.Throws<InvalidDataException>(() => LuaData.Read("ns.MapChart = { size = ... }", "ns.MapChart"));
    }

    [Fact]
    public void ReadsTheFilesOwnConstants()
    {
        const string labels = """
            local _, ns = ...
            local LAND_INK, LAND_GLOW = { 78, 44, 12 }, { 243, 189, 81 }
            ns.MapLabels = { { map = 947, ink = LAND_INK, glow = LAND_GLOW } }
            """;
        var label = (LuaTable)LuaData.Read(labels, "ns.MapLabels")!.List[0]!;
        Assert.Equal([78, 44, 12], label.Table("ink").Nums());
        Assert.Equal([243, 189, 81], label.Table("glow").Nums());
    }

    [Fact]
    public void JoinsStringsWithNamesGivenFromOutside()
    {
        const string caves = """
            local _, ns = ...
            local M = ns.Media.tex .. "MapCaveMend\\"
            ns.MapCaveMinimap = { { 0, { M .. "215101", 215102 } } }
            """;
        var known = new Dictionary<string, object?> { ["ns.Media.tex"] = "" };
        var pictures = ((LuaTable)LuaData.Read(caves, "ns.MapCaveMinimap", known)!.List[0]!).Table(2);
        Assert.Equal(@"MapCaveMend\215101", pictures[1]);
        Assert.Equal(215102.0, pictures[2]);
        Assert.Throws<InvalidDataException>(() => LuaData.Read(caves, "ns.MapCaveMinimap")); // (M unknown)
    }
}

public class OpenMapSettingsTests
{
    [Fact]
    public void ReadsTheSettingsThatChangeTheMapsLook()
    {
        const string saved = """
            OpenMapDB = {
            ["worldmap"] = {
            ["chart"] = true,
            ["desaturate"] = 0.25,
            ["unexplored"] = "dim",
            ["minimapFrom"] = 1,
            ["gapMinimap"] = true,
            ["underground"] = false,
            ["favorites"] = {
            "find",
            },
            },
            }
            """;
        Assert.Equal(new OpenMapSettings(true, 0.25, "dim", MinimapFrom: 1, GapMinimap: true, Underground: false), OpenMapSettings.Parse(saved));
    }

    [Fact]
    public void TakesOpenMapsDefaultsForWhatIsNotSaved()
    {
        Assert.Equal(OpenMapSettings.Defaults, OpenMapSettings.Parse("OpenMapDB = { [\"worldmap\"] = { } }"));
        Assert.Equal(OpenMapSettings.Defaults, OpenMapSettings.Parse("SomethingElse = { }"));
    }
}
