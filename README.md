# OMSI MapWorks

**A desktop editor for exploring, checking and editing OMSI 2 maps, with Windows x64 and native Linux x64 build targets.**

OMSI MapWorks is developed under the working name Mapforge. It reads maps and game assets from your local OMSI 2 installation. Inspect a map from above or in 3D, build roads and junctions, arrange scenery, and export your work as a separate map for OMSI. The project is under active development.

Mapforge keeps edits in a project workspace and leaves the source map untouched. Its file model preserves map data it does not yet understand, so existing records can travel through an edit and export without being rewritten.

## What you can do

- **Explore maps:** View textured terrain, roads, tracks and scenery in a continuous 2D map or a navigable 3D view. Large maps that use OMSI world coordinates are supported; they open in the background, so the window keeps responding, and the scenery nearest the view appears first.
- **Inspect and validate:** Review map contents, object and spline references, IDs, junction connections, timetable data, chrono variants and DLC usage in a report that links findings to their tiles.
- **See routes:** Display timetable lines, stops and the lanes their trips follow. Preview chrono variants for a selected date.
- **See AI paths:** Show the paths AI traffic and people use, from above or in 3D, by kind and direction, with their right of way, and find the path ends nothing joins.
- **Set the right of way and speeds:** With the Traffic rules tool, click or drag a sign (priority road, give way) onto an arm of any junction, and set an overtaking ban (first tab, with its own eraser) or a speed limit (Speed tab) on a road piece or a whole road; junctions built in the editor get their right of way from their main road. There is no stop sign and no "priority at the next junction" sign, because openOMSI reads them as give way and priority road.
- **Set traffic rules:** Give the lanes of a road or junction a speed limit and an amount of traffic, and say whether AI cars, buses and trucks may use them; bus lanes of your own road types keep cars out by themselves.
- **Connect lanes:** Choose which lane leads to which through a junction built in the editor, such as turning lanes, by clicking a lane in and a lane out; Auto markings then paints the direction arrows those lanes need.
- **Mark junctions and road pieces:** On a junction or a road piece built in the editor, the Markings tool places give-way lines, shark teeth, cycle crossings, red areas and arrows, and free points that snap to the kerb, the edge or a line. Auto markings lays a give-way line or shark teeth, a cycle crossing and a broken edge line at the mouth of a road piece.
- **Make road types:** Put a road together from lanes, as with the Road Builder mod for Cities: Skylines II: driving lanes each way, bus lanes, bike lanes, parking lanes, sidewalks, medians and shoulders with their widths and surfaces, dragged into place or started from a template, and choose the line between each two lanes. MapWorks writes it as an OMSI spline profile with kerbs, AI lanes and road markings chosen as on German roads, and you build it straight away, junctions included. Open a road type of your own again to change it everywhere it is built, junctions and undo included, save it as a new type or delete it once nothing uses it (saving over a road type your map uses asks first and says how many pieces and junctions change; road types of other projects open only to be saved as a new type, and a road type changed by undo on the map is marked as changed before you save over it); or start from any road of your installation, taken apart into its lanes. Lay tram tracks in the street, shared with cars or on their own, running straight through junctions built in the editor, and give lanes rows of trees, street lights or other objects that are laid whenever the road is built.
- **Edit chrono variants:** Make a variant that applies from a date on, such as road works, or edit an existing one. Place, move, turn and delete objects in it; the base map stays as it is. Objects of the base map that a variant moves become copies with new IDs, as OMSI's own variants do it. Change the object file of an object or of what hangs on it, such as the line plates of a bus stop, and edit its labels in the inspector, in the base map or in a variant. Set the traffic rules of lanes and the right of way of junctions in a variant too; the variant then carries the rule commands, and the preview of a date shows the paths with the rules the variants give. Give a spline another road type or take it away in a variant, as road works and demolitions do. Build new roads in a variant, such as a detour round road works. Switch lines off in a variant, as a closure does.
- **Work from the bottom bar:** The view and zoom controls, the tiles of the map, the project's name, the tools and the map's lists (AI paths, entry points, lines, chrono variants, map settings) sit in one bar below the map; each list opens as a popup above it. Right-click an object, a junction, a row of objects, a road, track or path, or the ground for what you can do with it, such as renaming a bus stop, opening the junction tools or deleting a row; the inspector opens from there when you need it, as a small window beside the selected element that follows it while you pan, zoom or orbit (the button in its header shows the full view; Esc closes it; Settings can keep it at the right edge instead). In 3D this works the same: click a road, track or path to select it (Ctrl adds more), then edit its properties, heights and traffic rules or delete it with Del; only reshaping a road with its handles stays in the view from above.
- **Edit scenery:** Place, move, rotate and delete objects, including multi-selection, undo and redo. Hang objects such as signs and lamp heads on the attachment points of others. Browse the objects available in your installation, and choose which of its object and spline folders the menus read (including the junctions MapWorks made for other projects), so that large installations with many add-ons stay quick.
- **Cross the street:** Give an arm of a junction built in the editor a pedestrian crossing in the Lanes tool; a footpath leads across the carriageway, joined to the pavement paths, so people can change the side of the street. The crossing gets zebra bars and a stop line before it, and the signal assistant gives it a light of its own with pedestrian heads, held green where no vehicle crosses it.
- **Put a crossing into a road:** In the road tool, switch on "Insert crossing" and click a road; a short piece of the same road with zebra bars, a lowered kerb and a footpath across it is cut in, so cars give way to people on it.
- **Park cars along a road:** In the road tool, switch on "Parking row" and click a road twice (start, end); car park objects stand beside its outermost lane on the side you clicked, in line with it, so openOMSI's cars can park in and pull out. A map without a parking list gets one.
- **Edit the parking list:** The Map tab of the project window has "Parking list...": tick which parked cars fill the map's car park objects; the choice is written to `parklist_p.txt` (or `parklist_p_n.txt` for a list number). The map check lists parking spaces that cars cannot use.
- **Set the daily traffic:** The Map tab has "Traffic curves...": drag a handle for each hour to set how many AI cars and how many passengers there are at that hour.
- **Draw paths:** With OMSI's invisible sidewalk and street (road tool, tab Other) you draw paths for people or vehicles on any map; their ends snap to the paths already there, such as the pavement path of a road, so a crossing can join both pavements.
- **Choose a path's width and direction:** While a path profile is chosen, the road tool shows "Path width (m)" and, for vehicle paths, "Both ways"; a path type with them is made for your project. A vehicle path that starts or ends on a lane takes the lane's direction.
- **Build roads:** Create OMSI spline roads straight, as curves through a control point or bending freely, as in Cities: Skylines, snapping to other roads and to right angles. Choose terrain-following or manually controlled heights. Generate junctions where roads meet, where a median ends as a kerbed island with a rounded nose or gives way to a left-turn lane with its taper, storage, markings and AI lane, draw their road markings between lane anchors with German line styles, restricted areas, pedestrian crossings and direction arrows, and fit terrain to roads built in the editor. On a road piece with junctions, Auto markings lays the give-way line or teeth (or both), the broken edge line across each mouth, and optionally a red cycle crossing and a cut edge line. Build a dual road with a wide median as two carriageways at once with Parallel, each with crossroads of its own where it crosses other roads. Lay rows of objects such as lamps or hedges along roads, then change or delete them.
- **Shape the ground:** Raise, lower, smooth, flatten or roughen the terrain with a brush, or lay an even ramp between two points, the way openMapper does; level the ground under houses; dig lakes and rivers and give tiles water; export the ground as a 16-bit height map and lay a height map back over the map. Roads fitted to the terrain stay fitted.
- **See the real place:** Place the map on the Earth and lay pictures from the air over its tiles, from Esri World Imagery or official orthophotos, without any API key, as openMapper does, or from Mapbox, MapTiler or your own tile server with your own key. Take the terrain heights from open elevation data too (single wrong pixels are removed, and lakes, rivers, docks and the sea from OpenStreetMap are laid flat under a water surface taken from their banks, because the elevation data is often wrong over water), or lay your own scan or old plan over the tiles and line it up by eye. The OpenStreetMap map, drawn from its data with the names of streets and stops, can lie on the tiles too. A map that does not lie on the Earth by itself can be placed exactly: pick a crossing in the map and paste its coordinates from any web map, set the scale, nudge the map by metres, or pick two crossings and paste both positions to fit its turn and scale; the pictures already loaded move along at once. The pictures stay in the project and are not exported.



Make lines on rails (train or tram) with the Rail switch of the Line tool, which writes the track files too. Rename and delete lines, trips and bus stops, change the stops of a trip and time single stops in the timetable dialog. Edit the vehicle groups of a map (depots with their buses, plain groups for traffic) in the Vehicles dialog of the Lines tab. Make bus lines on the map with the Line tool: click the bus stops in the order the bus serves them and the way over the map's vehicle lanes shows at once. Make the return trip from other stops or close a ring, lead the way over another road with waypoints, and save the line with its trips, then set the departures in the timetable editor.
Change the timetable of the map's lines: departures, tours with the days they run, trips at a regular interval, shifting a whole tour and the running time of each profile, written into the TTData files without touching the rest of them.
Paint the ground textures of a map with the terrain brush: choose one of the map's textures (or add one from the OMSI Texture folder), paint, erase or soften it with a hard or soft edge, and cover or clear a whole tile. The masks are written the way OMSI's own maps have them.
- **Work with map tiles:** Create a map from an installed map template, then add or remove tiles as the layout grows.
- **Report bugs:** Choose **Help > Report a bug...**, describe the problem, and your browser opens a new GitHub issue filled in with your text, your system and the end of the log; the whole log lies ready in a folder to drag into the issue. After a crash, or after MapWorks hung and had to be ended, the form opens by itself at the next start with the log of that session. Paths in your user folder and keys of picture sources are left out, and nothing is sent before you submit it on GitHub.
- **Windows setup.** Windows releases include `OMSI-MapWorks-<version>-Setup.exe` in the editor's own look. It installs MapWorks for you alone, without administrator rights, adds Start menu and desktop shortcuts and an entry in Windows' list of apps to remove it again.
- **Stay up to date.** MapWorks looks for a new release on GitHub at startup and under **Help > Check for updates...**. On Windows, **Install and restart** downloads and checks the update, replaces the program files and opens your project again. If installation fails, MapWorks keeps the previous version. You can skip a version or turn the automatic check off in the same window. On Linux, install updates manually from the GitHub release page.
- **Export safely:** Save edits in a `.omproj` project and export them into a separate OMSI map folder. The original map remains unchanged. Maps you made with MapWorks are your own: they open ready to edit and export back into their own folder.

- **Translations:** The interface is multilingual, with a language choice in Settings: English and German are written by hand; Czech, French, Italian, Polish, Portuguese and Spanish are machine translations that native speakers are welcome to correct. The map check report is translated too; error messages from the OMSI file layer are still English. The texts and the list of languages live in plain JSON files under [locales](locales/README.md), so anyone can add or improve a language with a pull request, without changing code; a built-in check validates every file.

## Current status

- **Hong Kong and Japan imagery:** Satellite and terrain includes keyless Hong Kong LandsD aerial imagery and basemap tiles from `mapapi.hkmapservice.gov.hk`, plus GSI aerial photos for Japan. The regional aerial sources take part in automatic imagery selection; the Hong Kong basemap can be selected manually.
- **Choose elevation data:** The Terrain tab offers **Best here**, Mapterhorn (512 px lossless WebP Terrarium), USGS 3DEP Float32 TIFF, the existing AWS Terrain Tiles, and Mapbox or MapTiler Terrain-RGB. Best here tries available sources in order and falls back when a source has no usable data. Attribution follows the source used. Mapbox and MapTiler reuse their satellite API keys; the More tab accepts custom Terrarium, Terrain-RGB and GeoTIFF elevation servers.
- **Import terrain by coordinates:** Load a local GeoTIFF or ArcInfo ASCII Grid (`.asc`, with an optional `.prj` beside it), then use **Place by map coordinates** on a geographically placed map. Supported systems are HK1980 (EPSG:2326), WGS84, Web Mercator and WGS84 UTM zones 1–60 north or south. The vertical offset defaults to −1.30 m for HK1980/HKPD data and can be changed. Import supports smoothing, relative heights, replace/add and undo/redo; terrain without a valid DEM sample or outside coverage keeps its existing height. Unknown projections need manual confirmation or selection of a supported CRS; an HK1980 suggestion based on the coordinate range can be overridden. GeoTIFFs must be north-up; rotated transforms are rejected. The new readers and coordinate math use pure C# without Unity dependencies or new external runtime dependencies. Live-service and visual player checks remain pending; validation details belong in the [development setup](Documentation/DevelopmentSetup.md).

- **FPS and Orbit camera modes:** Choose **Use FPS free-look in 3D** in **Settings > General**, or click the **FPS/Orbit** button in the 3D view to switch modes. Right-drag looks around from the camera's current position in FPS mode and rotates around the target in Orbit mode.

- **Custom keybinds:** Open **Settings > Keybinds** to change 3D camera controls and every tool shortcut, or reset them to defaults. Changes are saved immediately. Assigning a key clears its previous action within the same group. Camera movement and speed keys take priority in 3D, while tool shortcuts work normally in the top-down view. Escape cancels key capture without closing Settings.
- **3D camera flight:** Use **WASD** by default to fly forward/back along the camera direction and strafe horizontally; hold either **Shift** for 2.5× speed. The camera can look upward and pass freely through terrain at any height. Text fields, modal dialogs, the road builder and Ctrl/Cmd/Alt combinations pause flight.

- **Performance:** Multi-spline deletion refreshes the views once per batch. During map loading, eligible PNG/JPEG object textures are decoded by the existing background workers; Unity still uploads and compresses textures on the main thread.
- **Performance profiler:** Press **F8** and copy a report to see model, texture and spline-delete timings, object-loading progress at export, and which scopes and garbage collections coincided with the slowest frames.

- **Tile visibility:** In **Settings > General**, choose how many tiles the 3D view draws around its focus: 3, 5, 7 (the default), 10, 15, or Unlimited. The top-down view stays unlimited unless you turn on **Limit tiles in top-down view**. The settings take effect immediately and don’t change the map.

- **Native Linux x64:** The file picker matches supported file types regardless of case, and map imports can resolve differently cased tile, model, spline and texture paths. Linux and Windows builds and smoke tests for this patch are pending because Unity is unavailable in the local test environment. No Linux release artifact has been published for this patch.

- **Interface rework complete:** The interface rework is finished, with unified dialogs and cleaner bars and menus.
- **Readable at any size:** The interface follows the Windows display scale and has an **Interface size** setting (90 to 200 %) in Settings. Dialogs, menus and toolbars keep to the window at 100, 150 and 200 %.
- **Clearer text and controls:** Text and panel contrast were raised, and the keyboard focus ring shows only when you navigate with the keyboard.
- **Tidy up after an export:** Editing a junction or road piece writes a new object folder under `Sceneryobjects\Mapforge\<project>` each time, because undo needs the older ones. After an export, a dialog offers to delete the old versions that nothing names any more: no file of the project, no map of the installation, no export and not the undo history. It shows how many folders there are and how much disk space they free (less than their size when textures are shared as hard links). **Delete** removes them for good, **Keep** or Esc changes nothing; nothing is deleted without your click.
- **Consistent colours on the map:** Orange marks the active tile, light with a dark rim the selection, violet rail paths; red means only errors, yellow only warnings.
- **Consistent dialogs:** All dialogs share one layout, with Cancel on the left and the main button on the right. Esc closes only the top dialog, Enter confirms only in a dialog with a single text field, and a click beside a dialog does not close it. The map stays still behind open dialogs. The object and spline folders are in Settings under Content.
- **Objects list in the bottom bar:** A button beside the tile button lists every object placed on the map, grouped by object type, by tile or flat, with a search and a filter for base game, DLC and other content. A click selects the object and centres the map on it.
- **Contour lines (topology view):** A button at the right of the bottom bar draws contour lines over the terrain, in the top view and in 3D. The spacing is automatic for the zoom and the terrain or fixed from 0.25 to 10 m, a colour band by height is optional, a legend shows the height range, and the height under the pointer appears in the status bar. A switch in the road tool shows the same state.
- **Seasons:** The map settings and the New map dialog list each `[addseason]` entry with its kind (spring, autumn, winter, snowy winter, summer) and its first and last day. The presets fill the list, and you can add, change or remove single seasons; comments that belong to other parts of the file stay.
- **Crossing lights:** A pedestrian crossing on a road piece can get a light: the "Crossing on request" template gives the vehicles and the people their own groups, and the stop point holds the traffic only while somebody asks at the crossing.
- **Signal routes:** A button at the right of the bottom bar lists the signal routes of the map (`signalroutes.cfg`) with their signal, track pieces, speed limit and the signals they announce; problems are marked in yellow. Choosing a route shows its track in orange on the map with its signal, distant signal and next signal told apart by shape, and the context menu of a signal (an object or a row along a road) opens the list for that signal. Routes can be edited and deleted there, and new routes are planned from a signal over the track network: choose the signal, the end and one of the suggested ways, with an overlap past the signal and undo/redo.
- **Signal routes can be edited:** On a map you can edit, the details of the chosen route in the Signal routes list offer the kind, the aspect (proceed or proceed at reduced speed, which follows the speed limit), the distant and next signal (type an ID, pick a signal with the pipette in the map, or remove it) and the speed limit. A red button deletes the route after a question. Every change is one undo step and routes that differ from the original map are marked in yellow. (Needs testing by the owner.)
- **Signal routes can be created:** In the Signal routes list, *New route...* (or *New signal route...* in the menu of a signal) plans a route on a map you can edit: pick the signal with the pipette on the map, choose where the route ends (the next signal, a signal or a piece of track), look at the ways over the rails (the one chosen in orange, the others thin) and set whether it starts at the signal's own piece, how many pieces it runs on beyond the target signal, the kind, the aspect, the distant and next signal and a speed limit. The next signal is filled in from the way, the distant signal where the signal is its own distant signal on its other routes. *Create route* writes one undoable step; Esc drops the plan. A map without `signalroutes.cfg` gets one.
- **Signal routes stay consistent:** Deleting a track piece or signal a route uses is refused with the route's number. Deleting, retyping or moving an element into another tile updates the tile and path numbers of the routes in the same undo step; moving within a tile leaves `signalroutes.cfg` alone. The map check has a "Signal routes" topic.
- **Switches and rail paths:** Selecting a switch shows its branches on the map (in 2D and 3D) with their positions, and a route marks the switches it passes; the map check has a "Rail paths" section for switches and open track ends. (Owner-tested.)
- **Simpler Help menu:** It offers Check for updates, Report a bug and the wiki.
- **Turn the mouth of a junction piece:** The angle of the mouth of a road piece built in the editor can be changed by a round handle on the map (5 degree steps, Alt for free) or by the Angle field in the inspector, within the room the piece has; the side road is led to the moved end in one undo step. Acute mouths down to 20 degrees now build, with a mitred sidewalk, and the automatic taper flare at acute corners is capped at 15 m.
- **Move the mouth of a junction piece:** A diamond handle on the map or the Station field in the Inspector slides the mouth along the main road, within the room the piece has (up to 8 m on each side when it is placed); the object moves with it, and the side road follows. Esc or a right click cancels.
- **Faster marking edits:** Placing and dragging marking points on a road piece or junction takes noticeably less time, and the textures of a rebuilt object are shared with its previous version as hard links instead of being copied again.
- **Worn road markings:** The markings MapWorks makes at junctions and road pieces (lines, areas, arrows, sharks' teeth, cycle crossings, red areas) get a worn texture: patches and fine grain towards asphalt grey, with their edges kept straight. Road-type profile lines stay plain.

## Current limitations

Mapforge is still in development. Timetable data can be inspected but not edited. Chrono variants take objects, their object files and their labels so far; roads, rules and timetables of a variant cannot be edited yet. Some advanced OMSI records and tile-bound references also limit which structural edits are possible. See the [roadmap](Documentation/Roadmap.md) for project details.

Maps are written to work in [openOMSI](https://github.com/openOMSI-org/openOMSI); where it and OMSI 2 differ, openOMSI decides. OMSI 2 and its content are not included. Mapforge reads the files from an installation you provide; the game and its assets must be obtained separately.

On case-sensitive Linux filesystems, the importer prefers exact paths and does not guess when several differently cased files match. Other tools, such as the road type editor when copying texture companion files, may still need references to match the spelling on disk.

## Requirements

- Windows x64 or Linux x64
- Unity Hub and Unity Editor **6000.6.6f1**
- **Linux Build Support (Mono)** for Linux builds
- On Linux, `zenity` on `PATH` for file dialogs and `xdg-open` for report folders
- An OMSI 2 installation to open and render maps
- Git 2.x
- Visual Studio with the Unity workload or JetBrains Rider (recommended)

The project pins Universal Render Pipeline **17.6.0** in `Packages/manifest.json` and includes the resolved `Packages/packages-lock.json`.

## Open the project

1. Install Unity `6000.6.6f1` through Unity Hub.
2. In Unity Hub, select **Add > Add project from disk** and choose the repository root, where `Assets`, `Packages` and `ProjectSettings` are located.
3. Wait for Unity to resolve packages and finish importing the project.
4. Open `Assets/_Project/Scenes/EditorStartup.unity` and press **Play**.

To build a standalone Windows player, open **File > Build Profiles**, select Windows, make sure the startup scene is included, and build.

For Linux x64, install **Linux Build Support (Mono)** in Unity Hub, then make Linux the active build target in **File > Build Profiles**. Use **OMSI MapWorks > Build > Linux Player**, or run this from the project root with the editor closed:

```bash
"/path/to/Unity" -batchmode -nographics -quit -projectPath "$PWD" \
  -buildTarget Linux64 -executeMethod OmsiMapEditor.Editor.LinuxPlayerBuild.Build \
  -logFile /tmp/mapworks-linux-build.log
```

The player is `Builds/Linux/OMSIMapWorks.x86_64`. To package a release on a Linux host, run `bash Tools/BuildLinuxRelease.sh /path/to/Unity`. The wrapper builds in a separate output directory and produces `Builds/OMSI-MapWorks-<version>-linux-x64.tar.gz`. The archive contains a top-level `OMSI MapWorks` folder and excludes Unity's do-not-ship directories. After validation, attach it manually to the GitHub release alongside the unchanged Windows setup and ZIP. The same build guardrails apply on both platforms; see the [development setup](Documentation/DevelopmentSetup.md#kommandozeile).

## Open and export a map

1. Start Mapforge and choose **Open OMSI map**. Select the map's `global.cfg` from your OMSI installation.
2. Choose **File > Save map project as...** to create an editable project. Mapforge stores changes in a workspace beside the `.omproj` file.
3. When you're ready, choose **File > Export to OMSI...** and select a destination for the separate exported map.

You can also create a new map from the welcome screen or the **File** menu. It uses an installed map as a template for the required supporting files and settings. A map made this way opens ready to edit, with a project MapWorks keeps under `Documents\OMSI MapWorks\Projects`, and **Export to OMSI...** writes your edits back into its own folder.

## Project layout

- `Assets/_Project/Scripts/` — C# application modules, separated by assembly definitions
- `Assets/_Project/UI/` — UI Toolkit interface, styles and fonts
- `Assets/_Project/Scenes/` — startup scene
- `Assets/_Project/Settings/` — project rendering and application settings
- `Assets/_Project/Tests/Editor/` — Unity EditMode tests
- `Packages/` — pinned Unity package dependencies
- `Documentation/` — setup, architecture, design decisions, roadmap and OMSI format research

## Development

- [Development setup](Documentation/DevelopmentSetup.md)
- [Architecture](Documentation/Architecture.md)
- [Roadmap](Documentation/Roadmap.md)
- [Design decisions](Documentation/Decisions.md)
- [Corporate design](Documentation/CorporateDesign.md)
- [Refactoring audit](Documentation/RefactoringAudit.md), [performance baseline](Documentation/PerformanceBaseline.md) and [refactoring summary](Documentation/RefactoringSummary.md) of the post-1.0 stabilization (in German)
- [OMSI format research](Documentation/GrundorfFormatInventory.md), including [tile records](Documentation/TileRecordInventory.md), [scenery objects](Documentation/SceneryObjectInventory.md), [timetables and chrono variants](Documentation/TimetableChronoInventory.md)

Run the EditMode suite from Unity's **Window > General > Test Runner**. Detailed validation notes and command-line workflows are in the development setup guide. The built player measures itself with `-benchmark report.txt` next to `-openMap` or `-openProject`.

## License

OMSI MapWorks is licensed under the [GNU Affero General Public License v3.0](LICENSE). Third-party components and attributions are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). OMSI and its content are not part of this project.
