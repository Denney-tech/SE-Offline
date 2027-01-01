# Space Engineers Offline (`SEOffline.exe`)

Runs Space Engineers' own code headless, without launching the game. It was renamed from OfflineBaker on 2026-10-10.
Program: `bin/Release/SEOffline.exe`. Log: `%TEMP%\SEOffline\SEOffline.log`. Public repo (MIT): Denney-tech/SE-Offline; changes go through a pull request.

- **Build:** `dotnet build -c Release SEOffline.csproj`: the library (`Engine/`, `SEOffline.Engine.dll`: everything that touches
  the game) and the program (`Cli.cs`, the commands). Other .NET 4.8 projects reference the library (`Headless.cs`,
  README "As a library").
- **Purpose stays narrow:** game code run headless, with no generator or plugin logic in it. Enhancing it is part of
  other projects' work when they need the game's definitions or rules.
- **Transition rule (user, 2026-10-10):** SE Generator code that needs the game's definitions or rules (definitions
  parsing, airtightness, mount points, conveyor ports, masses, placement) moves here when that code is touched for
  other reasons. Prefer adding a command here over extending a Python re-derivation. There is no up-front port.
- **Users:** SE Generator (`generator/seoffline.py`, cached; `python -m generator doctor` checks it), SE World Tools
  scripts, blueprint checks (`check-bp`), Voxel Caves tests (`voxel-read --plugin`, which calls the plugin's
  `Init(null)`), Hired Hands (`~/Projects/SE-Mercenaries`: `bot-model`, `bt-check`), and SE Character Viewer
  (`~/Projects/SE-Character-Viewer`: `dump-character`, `dump-seats`).
- **No game code in this repo (it's public, MIT):** never port, paraphrase or paste a decompiled method. Call it instead, by
  reflection if it's private (`BareBlock` for methods that only read a definition, `GridScene` for the rest). Constants and
  a formula in our own words are fine. Never commit command output that holds game or mod assets.
- **Engine set-up mirrors the game's start-up:** `Engine.Start` sets `MyFinalBuildConstants.APP_VERSION` as
  `MyCommonProgramStartup` does, because plugins read it in `Init` (2026-11-21).
- **Commands:** `check-bp [--mod]`, `pb2xml`, `dump-blocks[-ext]`, `dump-meshes`, `dump-models [--mod --mod-only --items]`,
  `dump-character [--mod --clip --var --list --plugin]` (a skinned character by its Name, its skins and clip poses, sampled
  through the game's animation controller with `--var` controller variables, so plugins' patches apply), `dump-armor`, `dump-seats [--mod --character]` (where and how a character sits in each seat block), `bot-model --mod` (Hired Hands' model swap), `bt-check --mod --plugin` (the bot factory's behaviour
  types and tree compatibility, with plugins loaded first), `dump-fuel`, `dlcs-owned` (the Steam user's DLCs, as the game asks; refused while the game runs), `dump-physics`, `dump-weapons`, `dump-solar`, `render-stats`, the voxel commands
  (`bake`, `flatten`, `probe`, `voxel-read`, `--clipmap`), `make-asteroid`, `diag SIZE...`. Each prints its usage.
- **Menus and plugins' windows:** `ui OUTDIR STEP...` (`UiLook.cs`) opens live windows with a real player and writes what they draw;
  SE UI Viewer (`~/Projects/SE-UI-Viewer`) paints it. No window of any plugin is named here: steps press buttons by their text.
- **Live grids:** `grid-look`, `serve`, `grid-probe` and `dump-block-facts` load real grids in a real session
  (`Engine.CreateRealSession`, `GridScene`), so the game's block and grid systems can be asked directly. A `rooms`
  command (the game's gas system on a blueprint) is possible on top of this and is not built yet.
- **A new build of either changes the SE Generator's cache key**, so everything it cached is asked again. While its tests run,
  build to another folder: `dotnet build -c Release -o <folder>`.
- **The old OfflineBaker copy** in `~/Projects/SE-World-Tools/offline-baker`: never touch, reference or ask about
  it. The user cleans it up by hand.
- Errors go to stderr, never a dialog (see the global rules).
