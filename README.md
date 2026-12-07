# SideMap app

Draws your WoW: Forever map on a side monitor while the game stays fullscreen. Windows only. It only reads: nothing goes back into the game.

## How it works

An addon can't talk to another program, but it can draw. The SideMap addon (github.com/slgoodrich-dev/SideMap) draws its data as a strip of colored blocks along the top edge of the screen, ten times a second. The app reads the strip off the screen thirty times a second, like a screen recorder. No memory reading, no input. The layout is in the addon's README.

## Use

1. Install the SideMap addon: unzip its release into `World of Warcraft\_forever_\Interface\AddOns`. Log in.
2. Unzip this app's release anywhere and run `SideMap.exe`. Built from source, it's in `src/SideMapApp/bin/Release/net10.0-windows/`.

The window follows you. Browsing stops that; **Back to me**, middle-click, or 30 s with the mouse away brings it back.

- **Click** a map to open it, **right-click** to go up. The breadcrumbs go back.
- **Wheel** zooms through zone, continent and world. **Drag** pans.
- **Hover** a pin for its tip, land for its name and coordinates (with OpenMap, levels and fishing too).
- **Click** a dock or zone exit to open where it leads.
- **In a dungeon**, with ForeverDungeonJournal: its map, a tab per floor, the bosses' portraits and the entrance, named on hover. It opens on the floor the journal last showed.

## The map

Built from the game's files on first run and after each patch. Needs internet for WoWDBDefs' table layouts.

- **OpenMap on in game:** OpenMap's map, drawn as OpenMap draws it, with your OpenMap settings. Its art is copied once.
- **Otherwise:** the game's own map, explored land only. `/sidemap unexplored` shades in the rest.

## Pins

Questie's, Blizzard's quest markers where Questie has none, HandyNotes' (with their tooltips), flight points, your map pin and corpse. Also dungeon doors, docks, trams and portals, from the game's tables and EllesmereUI, where no HandyNotes plugin you have on shows them: DungeonRaidLocations or WoW Forever for doors, Traveler for the rest.

`/sidemap questie`, `/sidemap hn` and `/sidemap openmap` in game switch each off.

## Files

In `%LOCALAPPDATA%\SideMapApp\`: `settings.json` (`GamePath`, `Monitor`, `Window`), `maps\<build>\` (map pictures, the OpenMap copy, game pictures), `errors.txt`.

## Limits

- No position in instances, so no arrow on a dungeon's map.
- The game must be on the primary monitor, at least 1,456 px wide, with the strip showing.
- A quest pin's tip is the quest and its progress only.

## Build and test

- `dotnet build -c Release`
- `dotnet test`. With `set SIDEMAP_GAME_TEST=1`, it also builds the maps from the installed game.
- `SideMap.exe --render <map> <zoom> <x> <y> <file.png>` saves one view, no game needed.

## Release

1. Bump `<Version>` in `src/SideMapApp/SideMapApp.csproj`. Commit and push.
2. Tag it, with what changed as the message, and push the tag: `git tag -a v0.2.0 -m "What changed"`, then `git push origin v0.2.0`.

The Release workflow (`.github/workflows/release.yml`) checks the tag matches the version, runs the tests, builds one `SideMap.exe` with .NET inside, zips it with `LICENSE.txt`, `THIRD-PARTY-NOTICES.txt` and this README, and publishes a release with the tag's message as its notes. Run it by hand (Actions, Release, Run workflow) to build without releasing; the zip is kept on the run.

A change to the strip's layout (`Strip.Version` here, `VERSION` in the addon) needs a release of both together, and both notes say to update both.

## License

MIT. Built on others' work, whose licenses are in `THIRD-PARTY-NOTICES.txt`:

- **OpenMap** (MIT): `OpenMapGround.cs` and `OpenMapClose.cs` are translated from its `Map/Stitch.lua`, `Map/Chart.lua` and `Map/Close.lua`; dungeon entrances and docks are found after its `tools/map-data/build.py`, and `Places.cs` has its lists of Forever's own dungeons and sailings. Its art is copied from your install.
- **Blizzard**: map art, minimap pictures, the arrow and the font.
- **Questie** and **HandyNotes' plugins**: pins through the addon, and their pictures.
- **EllesmereUI**: doors, docks, trams, portals and zone exits, read from `EllesmereUIForeverEssentials_MapTravelData.lua` in your install. Its license reserves all rights, so none of its data is in this repo, tests included.
- **ForeverDungeonJournal**: dungeon maps through the addon, its pictures and patches.
- **wowdev**: `vendor/TACTSharp` (MIT, see `VENDORED.md`), DBCD and BLPSharp (MIT, NuGet) and WoWDBDefs (BSD-3-Clause code; its definitions, CC BY-SA 4.0, are downloaded while the app runs). BLPSharp uses TinyBCSharp (MIT).
