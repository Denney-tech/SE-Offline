# Space Engineers Offline

Runs Space Engineers' own code headless: no game window, no Steam, no renderer. It loads the installed game's
assemblies from its `Bin64` at runtime and never copies or ships them, so the player's install is the only source.
Tools that need the game's own answers call it rather than re-deriving them, among them:
- definitions, airtightness and per-face pressurization;
- meshes, models and armour tiles;
- blueprint loading and checks;
- the game's menus and plugins' windows;
- binary blueprint decoding;
- voxel bakes.

Formerly OfflineBaker, in SE-World-Tools/offline-baker (renamed 2026-10-10; that copy is left in place until its
callers have moved).

Depended on by:
- **SE Generator** (`~/Projects/SE-Generator`): it requires Space Engineers itself and this tool
  (`python -m generator doctor`).
- **SE World Tools:** the asteroid presets and the MES asteroid bases.

```
SEOffline list  --world DIR [--main GRID] [--radius M]
SEOffline bake  --world DIR --out FILE.vx2 --rocks PREFIX... [--main GRID] [--radius M] [--no-mods]
SEOffline probe FILE.vx2        full-resolution material count of one storage
SEOffline flatten IN.vx2 OUT.vx2 [--material NAME]
                                   a provider-backed storage (e.g. a seed-only generator-2 rock) rewritten
                                   as plain octree data, same size, content only; verified on reload
SEOffline load-cost FILE.vx2... time and memory to load storages (what the game pays per seed)
SEOffline voxel-read FILE.vx2 [--lod N] [--repeat N] [--box X Y Z EDGE] [--materials]
                     [--slice OUT.png x|y|z AT] [--surface X Y Z]... [--probe TEXT]... [--mod DIR|WORKSHOP_ID]... [--plugin DLL]...
                     [--clipmap low|normal|high|extreme|all --camera X Y Z]
                                   read a storage through its provider on worker threads, as the clipmap
                                   mesh jobs do: rock volume, time, memory held, provider exceptions
                                   (exit 3). Planet storages work too: the heightmap cache and planet-type
                                   register are added to the stand-in session.
                                   --box reads a cube (metres) instead of everything: the way to read a
                                   planet at fine detail. --materials also reads materials and counts solid
                                   voxels without one. --slice writes a cross-section PNG (white = rock)
                                   instead of the full read.
                                   --surface X Y Z (planets) skips the read and prints the surface answers at
                                   a storage position: closest surface point, height above it, the scatter
                                   query plants use, and the line test (SurfaceProbe.cs).
                                   --probe TEXT skips the read and calls each loaded plugin's
                                   public static string OfflineProbe(object storage, string args): a
                                   plugin's own headless checks, run against the loaded storage.
                                   --clipmap QUALITY --camera X Y Z (storage metres) skips the read and does
                                   what the game's voxel clipmap does when a camera arrives there, at that
                                   voxel quality (the game's presets: planet or asteroid): a clipmap of the
                                   game's own lays out its rings per LOD and tests every cell (one after
                                   another on the render thread) and the game's mesher on each mixed cell (worker
                                   threads). Prints cells, meshes, vertices and time per LOD (ClipmapRead.cs);
                                   --repeat runs each quality again warm. No render, no cell cache.
                                   --plugin loads a game/Pulsar plugin (IPlugin) and calls Init(null), so
                                   its Harmony patches apply to the game code being run (PluginHost.cs);
                                   its dependencies resolve from the plugin's folder
SEOffline diag                  asteroid materials + ore in freshly generated asteroids
SEOffline dump-blocks OUT.json [--world DIR]   every cube block (size, mass, mount points) as JSON,
                                                  in the AI Spaceship Generator's block_definitions.json layout
SEOffline dump-blocks-ext OUT.json [filter] [--world DIR] [--mod DIR|WORKSHOP_ID]...
                                                  size, centre, model offset, conveyor ports, dummies,
                                                  DLCs, airtightness + per-face pressurization, stats, and
                                                  the mod a block comes from (null: the game's); --mod and
                                                  --world load mods as the game does (the SE generator's
                                                  catalogue --add-mod)
SEOffline dump-fuel OUT.json [--mod DIR|ID]...  fuel as the game burns, makes and stores it: gases' energy density;
                                                  thrusters' fuel converters (L/s = MaxPowerConsumption / (density *
                                                  efficiency)); gas-fuelled power producers (L/s = output / their
                                                  multiplier); reactors (fuel items a second at full output);
                                                  ice-to-gas generators (L/s = ice a second * ratio);
                                                  tanks (gas, litres). The SE generator's fuel endurance
SEOffline dump-physics OUT.json [--mod DIR|ID]...  how grids move: the speed and turning caps (the environment
                                                  definition, as MyGridPhysics caps them) and the gyro system's
                                                  constants (torque divisor for light grids, dampening)
SEOffline dump-weapons OUT.json [--mod DIR|ID]...  weapon blocks and what they fire: fire rate, bursts and reload,
                                                  damage a shot (projectiles, explosions, penetrators' pools), range,
                                                  magazines; a railgun's capacitor (recharge time and draw)
SEOffline dump-solar OUT.json [--mod DIR|ID]...  solar panels: output, facing, one- or two-sided, pivot offset and
                                                  size, for the game's sun-angle and 8-pivot shading rule
SEOffline dump-events OUT.json [--mod DIR|ID]...  the event controller's events (and the other selection lists):
                                                  each list's UniqueSelectionId -> event type, as a block's
                                                  SelectedEvent stores it (9 = EventDoorOpened)
SEOffline wheel-bench OUT.json IN.txt          a rover's wheels in the game's physics (Havok through the game's
                                                  wrapper, its wheel constraint filled as the game fills it): how
                                                  much the springs carry before one bottoms out, and how it gets
                                                  up to speed on flat ground, as set and with the wheel settings
                                                  at their maximums (IN.txt: WheelBench.cs; the SE generator's
                                                  rover stats). physics-probe: does the physics run here
SEOffline dump-meshes OUT.json [Type/Sub ...]  triangle meshes (armour assembled from its tiles)
SEOffline dump-models OUTDIR [--lod N] [--mod DIR|ID]... [--mod-only] [--items] [Type/Sub ...]
                                                  complete models for a viewer: the chosen LOD (0 full), every
                                                  subpart (turret barrels, doors, piston stages) in its default
                                                  pose, normals, UVs and per-part materials with texture paths
                                                  (models.bin + models.json; the SE generator's `models` command).
                                                  With mods: their blocks' models from the mod's folder (--mod-only:
                                                  only the blocks a mod defines), each with its mod's folder
                                                  ("content": its textures resolve there first); failed models listed.
                                                  --items adds the models that are not blocks: items as
                                                  Item/Type/Sub (ammo boxes, components, tools) and missile ammo
                                                  as Ammo/Sub (torpedoes and missiles in flight)
SEOffline dump-armor OUT.json                  armour as the game draws it: each armour block's face tiles and
                                                  edges in all 24 orientations (GetCubeParts, AddBlockEdges), pattern
                                                  sizes, edge orientations and models, and sample pattern offsets
SEOffline dump-block-facts OUT.json [--mod DIR|ID]...
                                                  what the game answers about each block, asked of a live block
                                                  standing alone on a live grid: airtight faces, use points, upgrade
                                                  ports, components, mirroring, mounting (BlockFacts.cs)
SEOffline grid-look OUT.json FILE.sbc [--powered 0|1] [--mod DIR|ID]...
                                                  a blueprint as the game draws it, read off live grids after the
                                                  game's own updates: armour tiles and edges, moved parts, build
                                                  stages, each block's lights (as set, on, offline), and what every
                                                  LCD shows, built-in scripts included (GridLook.cs, ScreenLook.cs)
SEOffline serve [--mod DIR|ID]...              the same with the engine kept up: one request a line on stdin,
                                                  "look<TAB>OUT.json<TAB>FILE.sbc<TAB>0|1", each answered by a line
                                                  "@ok ..." or "@error ..."; the end of stdin ends it
SEOffline ui OUTDIR STEP... [--size WxH] [--character NAME] [--mod DIR|ID]... [--plugin DLL]...
                                                  the game's menus and plugins' windows, as the game tells its
                                                  renderer to draw them: live windows in the game's own screen
                                                  manager, with a real player and character in an empty world.
                                                  Steps, in order: terminal[:TAB], character (the Character
                                                  screen), click:TEXT[#N] (a button by its text in the window on
                                                  top), close[:all], shot:NAME (writes OUTDIR/NAME.json: sprites,
                                                  texts and clips in pixels; UiLook.cs). Painting it is another
                                                  program's job. The 3D scene behind a window isn't drawn
SEOffline grid-probe FILE.sbc|all              does a blueprint (or every block in the game) load as live grids here
SEOffline check-bp bp.sbc [-v] [--mod DIR|ID]... load a blueprint with the game's deserializer; check
                                                  definitions, mechanical links, toolbar/event references; with its
                                                  mods loaded, their blocks are known
SEOffline render-stats bp.sbc [--cells N,N...] [--out OUT.json] [--mod DIR|ID]...
                                                  what SE1's renderer is handed for a blueprint: armour tiles
                                                  (read off live grids, hidden faces removed by the game), render cells and
                                                  instanced armour draws per cell size (game: 30), model blocks'
                                                  render entities and instance-parts (GeometryStage2 batches them
                                                  per model), a GPU-culled armour projection, top block types
SEOffline pb2xml IN.sbcB5 OUT.sbc               a binary blueprint or prefab file (.sbcB5) written as XML by
                                                  the game's own serializer (the SE generator's auto-convert)
```

- **Exit codes:** 0 means ok, 1 means failure, 2 means a usage error, and 3 means a check failed or
  some answers are missing. After `bake`, 3 means the bake was written but failed verification; after `voxel-read`, that
  reads, meshes or probes failed (it writes no bake).
- **Build:** `dotnet build -c Release SEOffline.csproj` builds both. It targets net48 x64 and references the installed game's
  `Bin64` assemblies, which are resolved at runtime and never copied. Set `SE_BIN64` if the game
  lives elsewhere.
- **Log:** `%TEMP%\SEOffline\SEOffline.log`. Set `BAKER_TRACE=1` to print each start-up step.
- **Timing (Weaver, three rocks):** the engine starts in about 4 s and the bake takes about 4 s.

## As a library (`SEOffline.Engine.dll`)

Everything but the command line is in `Engine/`, built as `SEOffline.Engine.dll` beside the program. A .NET Framework 4.8
x64 program or test can reference it and use the game in its own process:

```csharp
static int Main(string[] args) => Headless.Run(() => MyProgram.Run(args));   // finds the game, runs, ends the process

// in MyProgram.Run:
Headless.Use();                                  // the game's definitions, in a live session; Headless.Use(mods) with mods
var grids = GridScene.Read("bp.sbc").Select(g => GridScene.Load(g)).ToList();
```

- **A test host owns `Main`:** call `Headless.Resolve()` before anything names a game type, and keep code that does in
  another method (the runtime loads a method's types when it compiles it).
- **Reference it without copying the game:** `<Reference Include="...SEOffline.Engine.dll" Private="false" />` plus a
  copy of that one file, and import `Game.props` for the game's assemblies. With `Private="true"` the build copies the
  game's DLLs along.
- **One game a process:** one set of mods at a time (`Headless.Use` with others loads the definitions and the session's
  components anew, as between two worlds; close your grids first), and a crash in the game's
  native code ends the process. The program keeps such a crash apart, and is the way in from .NET 8 or 10, which can't
  load the game's assemblies.

## How it starts the engine (`Engine/Engine.cs`)

The code here is our own: it calls the game's methods and copies none of them. Which ones to call, and in what order, was
learned by reading the decompiled game. SEToolbox's licence forbids reusing its code.

1. **Assemblies:** a resolver loads them from Bin64, and PATH gets Bin64 for native DLLs.
2. **Game settings:** `SpaceEngineersGame.SetupBasicGameInfo` and `SetupPerGameSettings`. These
   set `OffsetVoxelMapByHalfVoxel`, among others.
3. **File system and log:** `MyFileSystem.Init(Content, logDir)` comes first; the log only starts
   after it.
4. **Platform:** `MyVRageWindows.Init(...)` is the real Windows platform, which only builds wrappers.
   `MyRenderProxy.Initialize(new MyNullRender())` supplies a null renderer.
5. **Assertions:** they go to stderr, never to Abort/Retry/Ignore dialogs. App.config sets
   `assertuienabled=false`, and a stderr trace listener is re-added after the platform starts. A host program's own trace listeners stay, and
   its plain trace output isn't repeated on stderr.
6. **Stand-ins:**
   - an uninitialised `MySandboxGame` (voxel materials only load while one exists);
   - `MyPlugins` registration and `MyGlobalTypeMetadata.Init`;
   - an uninitialised `MySession` holding only the world's `Settings`. The asteroid generator
     reads `DepositsCountCoefficient`, `DepositSizeDenominator` and `VoxelGeneratorVersion`.
7. **Definitions:** they come from `MyDefinitionManager`'s private `LoadDefinitions` (base game
   plus the world's mods), followed by `InitVoxelMaterials()` only. The full `LoadData`
   post-processing covers UI, sounds and blocks, and crashes without a real game.
8. **Live grids** (`grid-look`, `serve`, `grid-probe`, `dump-block-facts`): these need a real session, so
   `Engine.CreateRealSession` makes a `MySession` with its components, the physics and the LCD scripts in place of
   the stand-in. `GridScene` loads the blueprint into it as the game does and removes it afterwards. The scene is
   quiet: programmable blocks lose their programs, and timers, sensors and event controllers lose their toolbars, so
   nothing in the design switches anything else while it is being looked at. For the lights, the design's own power
   sources give way to one source that is either on or off.

## Bake rules (shared with the in-game Voxel Baker script mod)

- **Rock placement:** as `MyVoxelMap.Init(objectBuilder)` does it: centre = saved min corner +
  R·size/2, plus a 0.5 m offset.
- **Voxel position:** voxel *v* sits at local position *v* (`MyVoxelCoordSystems`, a corner
  convention).
- **Target grid:** aligned with the largest unrotated rock, so that rock is copied voxel for voxel.
  Rotated rocks are resampled: content is trilinear, and material comes from the strongest
  neighbour. Overlaps merge by max content.
- **Verification:**
  - it reloads the output and checks there's no data provider;
  - solid/empty agreement at 20,000 random points per rock (≥ 99%);
  - material agreement (≥ 98%) and ore counts;
  - every base block's position in the originals against the bake (at most 0.5% of them, or 5 if that is more, may
    change side).
  - It also reports which rocks actually touch the base.

## License

MIT (`LICENSE`), for the code in this repository only.

- **The game is Keen Software House's.** Space Engineers, its code and its assets aren't in this repository and aren't
  covered by its licence. Running this needs your own copy of the game, and what you do with the game through it falls
  under [Keen's End User License Agreement](https://www.spaceengineersgame.com/eula/), which, among other things, allows
  non-commercial use only.
- **Don't publish extracted assets.** `dump-models`, `dump-meshes`, `dump-character`, `grid-look` and the voxel commands
  write out Keen's models, or a mod author's. Keep that output on your own computer.
- This is a fan-made tool, not made, endorsed or supported by Keen Software House.
