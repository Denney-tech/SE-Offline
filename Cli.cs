using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Sandbox.Definitions;
using Sandbox.Engine.Voxels;
using VRage.Game;
using VRage.Voxels;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    ///   SEOffline list  --world DIR [--main GRID] [--radius M]
    ///   SEOffline bake  --world DIR --out FILE.vx2 --rocks PREFIX... [--main GRID] [--radius M] [--no-mods]
    ///   SEOffline probe FILE.vx2
    /// Exit codes: 0 ok, 1 failure, 2 usage, 3 verification failed.
    /// </summary>
    public static class Cli
    {
        public static int Run(string[] args)
        {
            if (args.Length == 0)
                return Usage();
            if (args[0] == "grid-probe")
            {
                if (args.Length < 2)
                    return Usage();
                StartEngine(null, true);
                return args[1] == "all" ? GridScene.Sweep() : GridScene.Probe(args[1]);
            }
            if (args[0] == "grid-look" || args[0] == "serve")
            {
                // OUT.json FILE.sbc [--powered 0|1] [--mod DIR|WORKSHOP_ID]...; serve [--mod DIR|WORKSHOP_ID]...
                int first = args[0] == "serve" ? 1 : 3;
                if (args.Length < first)
                    return Usage();
                var modDirs = new List<string>();
                bool powered = true;
                for (int i = first; i < args.Length; i++)
                {
                    if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                    else if (args[i] == "--powered" && i + 1 < args.Length)
                        powered = args[++i] != "0";
                    else
                        return Usage();
                }
                if (!StartEngine(null, true, modDirs))
                    return 1;
                Engine.CreateRealSession(GridLook.Settings());
                return first == 1 ? GridLook.Serve() : GridLook.Run(args[1], args[2], powered);
            }
            if (args[0] == "physics-probe")
            {
                StartEngine(null, true);
                return WheelBench.Probe();
            }
            if (args[0] == "wheel-bench")
            {
                // OUT.json IN.txt: a rover's wheels in the game's physics (WheelBench.cs has IN.txt's lines)
                if (args.Length < 3)
                    return Usage();
                StartEngine(null, true);
                return WheelBench.Bench(args[1], args[2]);
            }
            if (args[0] == "make-asteroid")
            {
                // OUT.vx2 SEED SIZE [GENERATORSEED] [--mod DIR]...: a procedural generator-4 asteroid as the game saves one
                if (args.Length < 4)
                    return Usage();
                var mods = new List<string>();
                int generatorSeed = 0;
                for (int i = 4; i < args.Length; i++)
                {
                    if (args[i] == "--mod" && i + 1 < args.Length)
                        mods.Add(args[++i]);
                    else
                        generatorSeed = int.Parse(args[i]);
                }
                if (!StartEngine(null, mods.Count == 0, mods))
                    return 1;
                VoxelRead.EnsurePlanetSystems();        // heightmap pieces (planet-backed storages) need it
                float size = float.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);
                var providerType = typeof(MyStorageBase).Assembly.GetType("Sandbox.Game.World.Generator.MyCompositeShapeProvider");
                var provider = providerType.GetMethod("CreateAsteroidShape").Invoke(null, new object[] { int.Parse(args[2]), size, generatorSeed, (int?)4 });
                var storage = (MyStorageBase)Activator.CreateInstance(typeof(MyOctreeStorage), provider, VRage.Voxels.MyVoxelCoordSystems.FindBestOctreeSize(size));
                storage.Save(out byte[] data);
                File.WriteAllBytes(args[1], data);
                Console.WriteLine("{0}: {1} m storage, {2} bytes", args[1], storage.Size.X, data.Length);
                return 0;
            }
            if (args[0] == "diag")
            {
                // [SIZE...]: asteroid sizes in metres (default 200)
                var sizes = new List<float>();
                for (int i = 1; i < args.Length; i++)
                    sizes.Add(float.Parse(args[i], System.Globalization.CultureInfo.InvariantCulture));
                return Diag(sizes.Count == 0 ? new List<float> { 200f } : sizes);
            }
            if (args[0] == "dump-blocks-ext")
            {
                if (args.Length < 2)
                    return Usage();
                // OUT.json [filter] [--world DIR] [--mod DIR|WORKSHOP_ID]...: mods load as the game loads them
                string filter = null;
                WorldReader world = null;
                var modDirs = new List<string>();
                for (int i = 2; i < args.Length; i++)
                {
                    if (args[i] == "--world" && i + 1 < args.Length)
                        world = WorldReader.Load(args[++i], readGrids: false);
                    else if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                    else if (filter == null && !args[i].StartsWith("--"))
                        filter = args[i];
                    else
                        return Usage();
                }
                if (!StartEngine(world, world == null, modDirs))
                    return 1;
                return BlockDump.Run(args[1], filter);
            }
            if (args[0] == "dump-seats")
            {
                if (args.Length < 2)
                    return Usage();
                // OUT.json [filter] [--mod DIR|WORKSHOP_ID]... [--character NAME]...
                string filter = null;
                var modDirs = new List<string>();
                var characters = new List<string>();
                for (int i = 2; i < args.Length; i++)
                {
                    if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                    else if (args[i] == "--character" && i + 1 < args.Length)
                        characters.Add(args[++i]);
                    else if (filter == null && !args[i].StartsWith("--"))
                        filter = args[i];
                    else
                        return Usage();
                }
                if (!StartEngine(null, true, modDirs))
                    return 1;
                return SeatDump.Run(args[1], filter, characters);
            }
            if (args[0] == "dump-fuel" || args[0] == "dump-physics" || args[0] == "dump-weapons" || args[0] == "dump-solar" || args[0] == "dump-events" || args[0] == "dump-block-facts")
            {
                if (args.Length < 2)
                    return Usage();
                // OUT.json [--mod DIR|WORKSHOP_ID]...: mods' definitions as the game loads them
                var modDirs = new List<string>();
                for (int i = 2; i < args.Length; i++)
                {
                    if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                    else
                        return Usage();
                }
                if (!StartEngine(null, true, modDirs))
                    return 1;
                return args[0] == "dump-block-facts" ? BlockFacts.Run(args[1]) : args[0] == "dump-fuel" ? FuelDump.Run(args[1]) : args[0] == "dump-physics" ? PhysicsDump.Run(args[1])
                    : args[0] == "dump-solar" ? SolarDump.Run(args[1])
                    : args[0] == "dump-events" ? EventDump.Run(args[1]) : WeaponDump.Run(args[1]);
            }
            if (args[0] == "dlcs-owned")
            {
                if (args.Length != 2)
                    return Usage();
                if (DlcCheck.GameRunning())               // (before the engine: the game's Steam session left alone)
                    return DlcCheck.Run(args[1]);
                if (!StartEngine(null, true))
                    return 1;
                return DlcCheck.Run(args[1]);
            }
            if (args[0] == "dump-meshes")
            {
                if (args.Length < 2)
                    return Usage();
                StartEngine(null, true);
                return BlockDump.Meshes(args[1], args.Skip(2).ToList());
            }
            if (args[0] == "bot-model")
            {
                // SUBTYPE BOTS.SBC MODEL... --mod DIR...: re-initialise a mod's HumanoidBot definition per model
                if (args.Length < 4)
                    return Usage();
                var models = new List<string>();
                var modDirs = new List<string>();
                for (int i = 3; i < args.Length; i++)
                {
                    if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                    else
                        models.Add(args[i]);
                }
                if (models.Count == 0)
                    return Usage();
                if (!StartEngine(null, true, modDirs))
                    return 1;
                return BotModelCheck.Run(args[1], args[2], models);
            }
            if (args[0] == "ui")
            {
                // OUTDIR STEP... [--size WxH] [--character NAME] [--mod DIR|WORKSHOP_ID]... [--plugin DLL]...: menus and plugins' windows
                var positional = new List<string>();
                var modDirs = new List<string>();
                var plugins = new List<string>();
                var size = new Vector2I(1920, 1080);
                string character = null;
                for (int i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                    else if (args[i] == "--plugin" && i + 1 < args.Length)
                        plugins.Add(args[++i]);
                    else if (args[i] == "--character" && i + 1 < args.Length)
                        character = args[++i];
                    else if (args[i] == "--size" && i + 1 < args.Length)
                    {
                        var wh = args[++i].Split('x');
                        if (wh.Length != 2 || !int.TryParse(wh[0], out size.X) || !int.TryParse(wh[1], out size.Y) || size.X < 640 || size.Y < 480)
                            return Usage();
                    }
                    else if (args[i].StartsWith("--"))
                        return Usage();
                    else
                        positional.Add(args[i]);
                }
                if (positional.Count < 2)
                    return Usage();
                if (!StartEngine(null, true, modDirs))
                    return 1;
                Engine.CreateRealSession(GridLook.Settings());
                if (!PluginHost.Load(plugins))
                    return 1;
                return UiLook.Run(positional[0], positional.Skip(1).ToList(), size, character);
            }
            if (args[0] == "bt-check")
            {
                // BEHAVIORTYPE [TREE...] [--mod DIR|WORKSHOP_ID]... [--plugin DLL]...: the bot factory and tree compatibility
                if (args.Length < 2)
                    return Usage();
                var trees = new List<string>();
                var modDirs = new List<string>();
                var plugins = new List<string>();
                for (int i = 2; i < args.Length; i++)
                {
                    if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                    else if (args[i] == "--plugin" && i + 1 < args.Length)
                        plugins.Add(args[++i]);
                    else
                        trees.Add(args[i]);
                }
                if (!StartEngine(null, true, modDirs))
                    return 1;
                if (!PluginHost.Load(plugins))
                    return 1;
                return BehaviorCheck.Run(args[1], trees);
            }
            if (args[0] == "dump-models")
            {
                // OUTDIR [--lod N] [--mod DIR|WORKSHOP_ID]... [--mod-only] [--items] [Type/Subtype ...]
                if (args.Length < 2)
                    return Usage();
                int lod = 0;
                bool modOnly = false, items = false;
                var keys = new List<string>();
                var modDirs = new List<string>();
                for (int i = 2; i < args.Length; i++)
                {
                    if (args[i] == "--lod" && i + 1 < args.Length)
                        lod = int.Parse(args[++i]);
                    else if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                    else if (args[i] == "--mod-only")
                        modOnly = true;
                    else if (args[i] == "--items")
                        items = true;
                    else
                        keys.Add(args[i]);
                }
                if (!StartEngine(null, true, modDirs))
                    return 1;
                return ModelDump.Run(args[1], lod, keys, modOnly, items);
            }
            if (args[0] == "dump-character")
            {
                // DEFINITION OUTDIR [--mod DIR|WORKSHOP_ID]... [--clip NAME[@SECONDS]]... [--var NAME=VALUE]... [--plugin DLL]...
                // | --list [--mod ...]
                var positional = new List<string>();
                var clips = new List<string>();
                var modDirs = new List<string>();
                var plugins = new List<string>();
                var variables = new Dictionary<string, float>();
                bool list = false;
                for (int i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                    else if (args[i] == "--clip" && i + 1 < args.Length)
                        clips.Add(args[++i]);
                    else if (args[i] == "--plugin" && i + 1 < args.Length)
                        plugins.Add(args[++i]);
                    else if (args[i] == "--var" && i + 1 < args.Length)
                    {
                        // an animation controller variable for every clip, as the character sets it: sitting=1
                        var kv = args[++i].Split('=');
                        float value;
                        if (kv.Length != 2 || !float.TryParse(kv[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value))
                        {
                            Console.Error.WriteLine("error: --var wants NAME=VALUE, got " + args[i]);
                            return 2;
                        }
                        variables[kv[0].Trim().ToLowerInvariant()] = value;
                    }
                    else if (args[i] == "--list")
                        list = true;
                    else
                        positional.Add(args[i]);
                }
                if (!list && positional.Count < 2)
                    return Usage();
                if (!StartEngine(null, true, modDirs))
                    return 1;
                if (!PluginHost.Load(plugins))
                    return 1;
                return list ? CharacterDump.List() : CharacterDump.Run(positional[0], positional[1], clips, variables);
            }
            if (args[0] == "dump-armor")
            {
                if (args.Length < 2)
                    return Usage();
                StartEngine(null, true);
                return ArmorDump.Run(args[1]);
            }
            if (args[0] == "check-bp")
            {
                // bp.sbc [-v] [--mod DIR|WORKSHOP_ID]...: a modded blueprint's blocks checked against its mods' definitions
                if (args.Length < 2)
                    return Usage();
                var modDirs = new List<string>();
                for (int i = 2; i < args.Length; i++)
                    if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                if (!StartEngine(null, true, modDirs))
                    return 1;
                return BlueprintCheck.Run(args[1], args.Contains("-v"));
            }
            if (args[0] == "render-stats")
            {
                // bp.sbc [--cells N,N...] [--out OUT.json] [--mod DIR|WORKSHOP_ID]...: what SE1's renderer is handed
                if (args.Length < 2)
                    return Usage();
                var modDirs = new List<string>();
                int[] cells = { 30, 60, 90, 120 };
                string outPath = null;
                for (int i = 2; i < args.Length; i++)
                {
                    if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                    else if (args[i] == "--out" && i + 1 < args.Length)
                        outPath = args[++i];
                    else if (args[i] == "--cells" && i + 1 < args.Length)
                        cells = args[++i].Split(',').Select(int.Parse).ToArray();
                    else
                        return Usage();
                }
                if (!StartEngine(null, true, modDirs))
                    return 1;
                Engine.CreateRealSession(GridLook.Settings());
                return RenderStats.Run(args[1], cells, outPath);
            }
            if (args[0] == "pb2xml")
            {
                if (args.Length < 3)
                    return Usage();
                StartEngine(null, true);
                return BlueprintCheck.PbToXml(args[1], args[2]);
            }
            if (args[0] == "dump-blocks")
                return args.Length >= 2 ? DumpBlocks(args[1], args.Skip(2).ToArray()) : Usage();
            if (args[0] == "probe")
                return args.Length >= 2 ? Probe(args[1]) : Usage();
            if (args[0] == "load-cost")
            {
                // FILE.vx2...: time and memory to load storages the way the game's definition cache does
                if (args.Length < 2)
                    return Usage();
                StartEngine(null, true);
                var keep = new List<MyStorageBase>();
                foreach (var f in args.Skip(1))
                {
                    GC.Collect();
                    long before = GC.GetTotalMemory(true);
                    var sw = Stopwatch.StartNew();
                    var st = MyStorageBase.LoadFromFile(f, null, false, false);
                    double secs = sw.Elapsed.TotalSeconds;
                    keep.Add(st);
                    long after = GC.GetTotalMemory(true);
                    Console.WriteLine("{0}: {1:F1} s, managed memory +{2:N0} MB, process working set {3:N0} MB",
                        Path.GetFileName(f), secs, (after - before) >> 20, Process.GetCurrentProcess().WorkingSet64 >> 20);
                }
                GC.KeepAlive(keep);
                return 0;
            }
            if (args[0] == "voxel-read")
            {
                // FILE.vx2 [--lod N] [--repeat N] [--box X Y Z EDGE] [--mod DIR|WORKSHOP_ID]... [--plugin DLL]...
                if (args.Length < 2)
                    return Usage();
                int lod = 0, repeat = 1;
                var modDirs = new List<string>();
                var plugins = new List<string>();
                int[] region = null;
                for (int i = 2; i < args.Length; i++)
                {
                    if (args[i] == "--lod" && i + 1 < args.Length)
                        lod = int.Parse(args[++i]);
                    else if (args[i] == "--repeat" && i + 1 < args.Length)
                        repeat = int.Parse(args[++i]);
                    else if (args[i] == "--mod" && i + 1 < args.Length)
                        modDirs.Add(args[++i]);
                    else if (args[i] == "--plugin" && i + 1 < args.Length)
                        plugins.Add(args[++i]);
                    else if (args[i] == "--materials")
                        VoxelRead.Materials = true;
                    else if (args[i] == "--probe" && i + 1 < args.Length)
                        VoxelRead.Probes.Add(args[++i]);
                    else if (args[i] == "--surface" && i + 3 < args.Length)
                        VoxelRead.SurfacePoints.Add(new VRageMath.Vector3(Metres(args[++i]), Metres(args[++i]), Metres(args[++i])));
                    else if (args[i] == "--slice" && i + 3 < args.Length)
                    {
                        // OUT.png AXIS(x|y|z) AT(metres): a cross-section image instead of the full read
                        VoxelRead.SlicePath = args[++i];
                        VoxelRead.SliceAxis = "xyz".IndexOf(args[++i].ToLowerInvariant());
                        VoxelRead.SliceAt = int.Parse(args[++i]);
                        if (VoxelRead.SliceAxis < 0)
                            return Usage();
                    }
                    else if (args[i] == "--clipmap" && i + 1 < args.Length)
                    {
                        // QUALITY (low .. extreme, 0 .. 3, or all): what the game's clipmap reads and meshes around --camera
                        string q = args[++i].ToLowerInvariant();
                        int named = Array.IndexOf(new[] { "low", "normal", "high", "extreme" }, q);
                        ClipmapRead.Quality = q == "all" ? 4 : named >= 0 ? named : int.Parse(q);
                    }
                    else if (args[i] == "--camera" && i + 3 < args.Length)
                        ClipmapRead.Camera = new Vector3I(int.Parse(args[++i]), int.Parse(args[++i]), int.Parse(args[++i]));
                    else if (args[i] == "--box" && i + 4 < args.Length)
                        region = new[] { int.Parse(args[++i]), int.Parse(args[++i]), int.Parse(args[++i]), int.Parse(args[++i]) };
                    else
                        return Usage();
                }
                if (!StartEngine(null, true, modDirs))
                    return 1;
                if (!PluginHost.Load(plugins))
                    return 1;
                return VoxelRead.Run(args[1], lod, repeat, region);
            }
            if (args[0] == "flatten")
            {
                // IN.vx2 OUT.vx2 [--material NAME]: base game definitions only
                if (args.Length < 3)
                    return Usage();
                string material = args.Length >= 5 && args[3] == "--material" ? args[4] : "Stone_01";
                StartEngine(null, true);
                return Flatten.Run(args[1], args[2], material);
            }
            var opts = Options.Parse(args.Skip(1).ToArray());
            if (opts == null)
                return Usage();
            switch (args[0])
            {
                case "list": return opts.World == null ? Usage() : List(opts);
                case "bake": return opts.World == null || opts.Out == null || opts.Rocks.Count == 0 ? Usage() : Bake(opts);
                default: return Usage();
            }
        }

        private static int Usage()
        {
            Console.Error.WriteLine("usage:\n  SEOffline list  --world DIR [--main GRID] [--radius M]\n"
                + "  SEOffline bake  --world DIR --out FILE.vx2 --rocks PREFIX... [--main GRID] [--radius M] [--no-mods]\n"
                + "  SEOffline probe FILE.vx2\n"
                + "  SEOffline flatten IN.vx2 OUT.vx2 [--material NAME]  (provider-backed storage -> plain octree data, content only)\n"
                + "  SEOffline voxel-read FILE.vx2 [--lod N] [--repeat N] [--box X Y Z EDGE] [--materials] [--slice OUT.png x|y|z AT] [--surface X Y Z] [--probe TEXT]\n"
                + "        [--clipmap low|normal|high|extreme|all --camera X Y Z]  (what the game's voxel clipmap meshes around a camera, per voxel quality)\n"
                + "                       [--mod DIR|WORKSHOP_ID]... [--plugin DLL]...  (read a storage through its provider; plugins' patches apply)\n"
                + "  SEOffline dump-blocks-ext OUT.json [filter] [--world DIR] [--mod DIR|WORKSHOP_ID]...  (sizes, conveyor ports, dummies, stats, mod)\n"
                + "  SEOffline dlcs-owned OUT.json  (which DLCs the Steam user owns, asked as the game asks; Steam shows SE playing a moment)\n"
                + "  SEOffline dump-seats OUT.json [filter] [--mod DIR|WORKSHOP_ID]... [--character NAME]...  (seats: model, character dummy, backpack, sit clip per character)\n"
                + "  SEOffline dump-fuel OUT.json [--mod DIR|WORKSHOP_ID]...  (gases' energy density, thrusters' fuel converters)\n"
                + "  SEOffline dump-physics OUT.json [--mod DIR|WORKSHOP_ID]...  (speed and turning caps, gyro constants)\n"
                + "  SEOffline dump-weapons OUT.json [--mod DIR|WORKSHOP_ID]...  (weapon blocks: fire rate, bursts, damage)\n"
                + "  SEOffline dump-solar OUT.json [--mod DIR|WORKSHOP_ID]...  (solar panels: facing, sides, output)\n"
                + "  SEOffline dump-events OUT.json [--mod DIR|WORKSHOP_ID]...  (event controller events by selection id)\n"
                + "  SEOffline physics-probe  (does the game's physics run here)\n"
                + "  SEOffline wheel-bench OUT.json IN.txt  (a rover's wheels in the game's physics: spring load, acceleration)\n"
                + "  SEOffline dump-meshes OUT.json [Type/Subtype ...]  (triangle meshes for a viewer)\n"
                + "  SEOffline dump-models OUTDIR [--lod N] [--mod DIR|WORKSHOP_ID]... [--mod-only] [--items] [Type/Subtype|Model/PATH ...]\n"
                + "                       (complete models, subparts and materials; with mods, their blocks' models too;\n"
                + "                       --items adds item models as Item/Type/Subtype and missile models as Ammo/Subtype)\n"
                + "  SEOffline dump-character NAME OUTDIR [--mod DIR|WORKSHOP_ID]... [--clip NAME[@SECONDS]]...\n"
                + "                       [--var NAME=VALUE]... [--plugin DLL]...\n"
                + "  SEOffline dump-character --list [--mod DIR|WORKSHOP_ID]...\n"
                + "                       (a character for SE Character Viewer: skinned mesh, bones, materials, skins and\n"
                + "                       clip poses, all from the game's code, clips through its animation controller so\n"
                + "                       plugins' patches apply; --list: characters, animations, asset modifiers)\n"
                + "  SEOffline dump-block-facts OUT.json [--mod DIR|WORKSHOP_ID]...  (what a live block answers: airtight faces, use points,\n"
                + "                       upgrade ports, components, mirroring, mounting)\n"
                + "  SEOffline grid-look OUT.json FILE.sbc [--powered 0|1] [--mod DIR|WORKSHOP_ID]...  (a blueprint as the game draws it:\n"
                + "                       armour tiles and edges, moved parts, build stages, lights, LCD pictures)\n"
                + "  SEOffline serve [--mod DIR|WORKSHOP_ID]...  (keeps the engine up and answers grid-look requests on stdin)\n"
                + "  SEOffline grid-probe FILE.sbc|all  (does a blueprint, or every block, load as live grids here)\n"
                + "  SEOffline dump-armor OUT.json  (armour tiles, pattern offsets and edges as the game draws them)\n"
                + "  SEOffline bot-model SUBTYPE BOTS.SBC MODEL... --mod DIR...  (re-initialise a mod's HumanoidBot definition with one\n"
                + "                       character model, as a mod script can, and check the bot spawn's model pick follows)\n"
                + "  SEOffline bt-check BEHAVIORTYPE [TREE...] [--mod DIR|WORKSHOP_ID]... [--plugin DLL]...  (build the game's bot factory\n"
                + "                       with plugins loaded, list a behaviour's actions, and check trees against them as a new bot does)\n"
                + "  SEOffline ui OUTDIR STEP... [--size WxH] [--character NAME] [--mod DIR|WORKSHOP_ID]... [--plugin DLL]...\n"
                + "                       (menus and plugins' windows as the game draws them; steps: terminal[:TAB], character,\n"
                + "                       click:TEXT[#N], close[:all], shot:NAME)\n"
                + "  SEOffline check-bp bp.sbc [-v] [--mod DIR|WORKSHOP_ID]...  (load a blueprint with the game's deserializer and\n"
                + "                       check references; with its mods, their blocks are known)\n"
                + "  SEOffline render-stats bp.sbc [--cells N,N...] [--out OUT.json] [--mod DIR|WORKSHOP_ID]...  (what SE1's renderer\n"
                + "                       is handed: armour tiles after hidden-face removal, render cells, draws per pass by cell size)\n"
                + "  SEOffline pb2xml IN.sbcB5 OUT.sbc  (a binary blueprint or prefab file as XML, by the game's serializer)\n"
                + "  SEOffline dump-blocks OUT.json [--world DIR]   (block definitions for the AI Spaceship Generator)");
            return 2;
        }

        private class Options
        {
            public string World, Out, Main;
            public double Radius = 1500;
            public bool NoMods;
            public List<string> Rocks = new List<string>();

            /// <summary>Their value is the next word, unless that is an option itself: a grid may be named "-- Base --".</summary>
            private static readonly string[] WithValue = { "--world", "--out", "--main", "--radius" };

            /// <summary>Null for an option that isn't known or lacks its value.</summary>
            public static Options Parse(string[] a)
            {
                var o = new Options();
                for (int i = 0; i < a.Length; i++)
                {
                    if (WithValue.Contains(a[i]) && (i + 1 >= a.Length || WithValue.Contains(a[i + 1]) || a[i + 1] == "--no-mods" || a[i + 1] == "--rocks"))
                    {
                        Console.Error.WriteLine("error: " + a[i] + " wants a value");
                        return null;
                    }
                    switch (a[i])
                    {
                        case "--world": o.World = a[++i]; break;
                        case "--out": o.Out = a[++i]; break;
                        case "--main": o.Main = a[++i]; break;
                        case "--radius":
                            if (!double.TryParse(a[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out o.Radius)
                                || !(o.Radius >= 0))                      // (NaN too)
                            {
                                Console.Error.WriteLine("error: --radius wants metres, got " + a[i]);
                                return null;
                            }
                            break;
                        case "--no-mods": o.NoMods = true; break;
                        case "--rocks":
                            while (i + 1 < a.Length && !a[i + 1].StartsWith("--"))
                                o.Rocks.Add(a[++i]);
                            break;
                        default:
                            Console.Error.WriteLine("error: unknown option " + a[i]);
                            return null;
                    }
                }
                return o;
            }
        }

        private static float Metres(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>A file written whole beside its place, then put there: an interrupted write leaves the old one.</summary>
        private static void Put(string temporary, string path)
        {
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }

        private static string LogDir => Path.Combine(Path.GetTempPath(), "SEOffline");

        private static bool StartEngine(WorldReader world, bool noMods, List<string> modDirs = null)
        {
            var sw = Stopwatch.StartNew();
            Engine.Start(LogDir, world?.Settings ?? new MyObjectBuilder_SessionSettings());
            var mods = new List<MyModContext>();
            foreach (var m in modDirs ?? new List<string>())
            {
                string dir;
                try
                {
                    dir = Headless.ModFolder(m);
                }
                catch (DirectoryNotFoundException e)
                {
                    Console.Error.WriteLine("error: " + e.Message);
                    return false;
                }
                var ctx = new MyModContext();
                ctx.Init(Path.GetFileName(dir.TrimEnd('\\', '/')), null, dir);
                mods.Add(ctx);
            }
            if (world != null && !noMods)
            {
                foreach (var (mod, path) in world.ResolveMods(Engine.Bin64))
                {
                    if (path == null)
                    {
                        Console.WriteLine("  mod not found locally, skipped: {0} ({1})", mod.FriendlyName ?? mod.Name, mod.PublishedFileId);
                        continue;
                    }
                    var ctx = new MyModContext();
                    ctx.Init(mod.FriendlyName ?? mod.Name, null, path);
                    mods.Add(ctx);
                }
            }
            Engine.LoadDefinitions(mods);
            Console.WriteLine("engine up in {0:F1} s ({1} voxel materials, {2} mods)", sw.Elapsed.TotalSeconds,
                MyDefinitionManager.Static.VoxelMaterialCount, mods.Count);
            return true;
        }

        // ------------------------------------------------------------------ list

        private static int List(Options o)
        {
            var world = WorldReader.Load(o.World, readGrids: true);
            var main = PickMain(world, o.Main);
            var station = StationGrids(world, main, o.Radius);
            var box = BoundingBoxD.CreateInvalid();
            foreach (var g in station)
                foreach (var p in BlockPositions(g))
                    box.Include(p);

            Console.WriteLine("grids ({0}); base = '{1}' + grids within {2} m:", world.Grids.Count, main.Name, o.Radius);
            foreach (var g in world.Grids.OrderByDescending(g => g.BlockMins.Count).Take(25))
                Console.WriteLine("  {0}{1,-30} {2,5} blocks {3,-6} {4}", station.Contains(g) ? "*" : " ", g.Name, g.BlockMins.Count,
                    g.GridSize > 1 ? "large" : "small", g.IsStatic ? "static" : "");
            Console.WriteLine("base bounding box: {0:F0} x {1:F0} x {2:F0} m", box.Size.X, box.Size.Y, box.Size.Z);

            Console.WriteLine("voxel maps ({0}), nearest to the base first:", world.VoxelMaps.Count);
            foreach (var v in world.VoxelMaps
                .Select(v => new { v, d = Vector3D.Distance(box.Center, v.MinCorner) })
                .OrderBy(x => x.d))
            {
                string rotated = Vector3.Distance(v.v.Forward, Vector3.Forward) < 1e-3f && Vector3.Distance(v.v.Up, Vector3.Up) < 1e-3f ? "" : " rotated";
                Console.WriteLine("  {0,-56} {1,6:F0} m from base{2}", v.v.StorageName, v.d, rotated);
            }
            Console.WriteLine("(run 'bake' to see which rocks actually touch the base's blocks)");
            return 0;
        }

        private static GridInfo PickMain(WorldReader world, string name)
        {
            var main = name == null
                ? world.Grids.OrderByDescending(g => g.IsStatic).ThenByDescending(g => g.BlockMins.Count).FirstOrDefault()
                : world.Grids.FirstOrDefault(g => g.Name == name);
            return main ?? throw new ArgumentException("main grid not found: " + (name ?? "(none in world)"));
        }

        private static List<GridInfo> StationGrids(WorldReader world, GridInfo main, double radius) =>
            world.Grids.Where(g => Vector3D.Distance(g.World.Translation, main.World.Translation) <= radius).ToList();

        private static IEnumerable<Vector3D> BlockPositions(GridInfo g) =>
            g.BlockMins.Select(m => Vector3D.Transform(new Vector3D(m) * g.GridSize, g.World));

        // ------------------------------------------------------------------ bake

        private static int Bake(Options o)
        {
            var world = WorldReader.Load(o.World, readGrids: true);
            StartEngine(world, o.NoMods);
            Console.WriteLine("world settings: DepositsCountCoefficient {0}, DepositSizeDenominator {1}, VoxelGeneratorVersion {2}",
                world.Settings.DepositsCountCoefficient, world.Settings.DepositSizeDenominator, world.Settings.VoxelGeneratorVersion);

            var baker = new Baker();
            foreach (var prefix in o.Rocks)
            {
                var matches = world.VoxelMaps.Where(v => v.StorageName.StartsWith(prefix, StringComparison.Ordinal)).ToList();
                if (matches.Count == 0)
                    throw new ArgumentException("no voxel map starts with " + prefix);
                foreach (var m in matches)
                    if (!baker.Sources.Any(s => s.Info == m))
                        baker.AddSource(m);
            }
            baker.Plan();
            foreach (var s in baker.Sources)
                Console.WriteLine("  source {0}: {1} m box, {2}, provider {3}", s.Info.StorageName, s.Size.X,
                    s.Aligned ? "copied voxel for voxel" : "resampled (rotated or off-grid)", s.Storage.DataProvider?.GetType().Name ?? "none");
            Console.WriteLine("target: {0} m storage, corner {1}", baker.Size, baker.Corner);

            var sw = Stopwatch.StartNew();
            int lastPct = -1;
            int chunks = baker.Bake((done, total) =>
            {
                int pct = 100 * done / total;
                if (pct / 10 != lastPct / 10)
                {
                    Console.WriteLine("  {0}% ({1}/{2} chunks)", pct, done, total);
                    lastPct = pct;
                }
            });
            var data = baker.Save();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(o.Out)));
            string name = Path.GetFileNameWithoutExtension(o.Out);
            string manifestPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(o.Out)), name + ".manifest.xml");
            File.WriteAllBytes(o.Out + ".tmp", data);
            File.WriteAllText(manifestPath + ".tmp", baker.Manifest(name, data.Length));
            Put(o.Out + ".tmp", o.Out);
            Put(manifestPath + ".tmp", manifestPath);
            Console.WriteLine("baked {0} chunks in {1:F1} s -> {2} ({3} KB) + {4}", chunks, sw.Elapsed.TotalSeconds, o.Out, data.Length / 1024, Path.GetFileName(manifestPath));

            return Verify(baker, world, o) ? 0 : 3;
        }

        /// <summary>
        /// Reloads the baked file and compares it with the sources: (1) content at random points in
        /// the rocks, (2) the base's blocks - each block's position is sampled in the sources and in
        /// the bake, so a misplaced or blurred bake shows up as blocks moving into or out of rock.
        /// Also reports which rocks actually touch the base.
        /// </summary>
        private static bool Verify(Baker baker, WorldReader world, Options o)
        {
            var baked = MyStorageBase.LoadFromFile(o.Out, null, false, false);
            var scratch = new MyStorageData();
            bool ok = baked != null && baked.Size == new Vector3I(baker.Size) && baked.DataProvider == null;
            Console.WriteLine("verify: reloaded {0} m storage, provider {1}", baked?.Size.X, baked?.DataProvider?.GetType().Name ?? "none");

            var rng = new Random(12345);
            int samples = 0, solidAgree = 0, bigDiff = 0, bothSolid = 0, materialAgree = 0, oreSrc = 0, oreBaked = 0;
            foreach (var s in baker.Sources)
            {
                for (int i = 0; i < 20000; i++)
                {
                    var local = new Vector3D(rng.NextDouble(), rng.NextDouble(), rng.NextDouble()) * new Vector3D(s.Size);
                    var world_ = Vector3D.Transform(local - s.Half, s.World);
                    baker.SampleBoth(baked, world_, scratch, out byte a, out byte ma, out byte b, out byte mb);
                    samples++;
                    if ((a >= 128) == (b >= 128)) solidAgree++;
                    if (Math.Abs(a - b) > 96) bigDiff++;
                    if (a >= 128 && b >= 128)
                    {
                        bothSolid++;
                        if (ma == mb) materialAgree++;
                    }
                    if (a >= 128 && IsOre(ma)) oreSrc++;
                    if (b >= 128 && IsOre(mb)) oreBaked++;
                }
            }
            double agree = 100.0 * solidAgree / samples;
            double matAgree = bothSolid == 0 ? 100 : 100.0 * materialAgree / bothSolid;
            Console.WriteLine("verify: {0} random points, solid/empty agree {1:F2}%, large content differences {2}", samples, agree, bigDiff);
            Console.WriteLine("verify: material agrees at {0:F2}% of {1} solid points; ore at {2} points in the sources, {3} in the bake",
                matAgree, bothSolid, oreSrc, oreBaked);
            ok &= agree >= 99.0 && matAgree >= 98.0 && Math.Abs(oreSrc - oreBaked) <= Math.Max(3, oreSrc / 20);

            if (world.Grids.Count > 0)
            {
                var main = PickMain(world, o.Main);
                var station = StationGrids(world, main, o.Radius);
                int blocks = 0, inRockSrc = 0, inRockBaked = 0, changed = 0;
                var touching = new Dictionary<string, int>();
                foreach (var g in station)
                    foreach (var p in BlockPositions(g))
                    {
                        blocks++;
                        byte a = baker.SampleSources(p, scratch), b = baker.SampleBaked(baked, p, scratch);
                        if (a >= 128) inRockSrc++;
                        if (b >= 128) inRockBaked++;
                        if ((a >= 128) != (b >= 128)) changed++;
                        foreach (var s in baker.Sources)
                        {
                            var l = Vector3D.Transform(p, s.InvWorld) + s.Half;
                            if (l.X < -3 || l.Y < -3 || l.Z < -3 || l.X > s.Size.X + 3 || l.Y > s.Size.Y + 3 || l.Z > s.Size.Z + 3)
                                continue;
                            if (Near(s, l, scratch))
                                touching[s.Info.StorageName] = touching.TryGetValue(s.Info.StorageName, out int k) ? k + 1 : 1;
                        }
                    }
                Console.WriteLine("verify: {0} base blocks; inside solid rock: {1} in the sources, {2} in the bake; {3} changed side",
                    blocks, inRockSrc, inRockBaked, changed);
                foreach (var s in baker.Sources)
                    Console.WriteLine("  {0}: {1} blocks within 3 m of its rock{2}", s.Info.StorageName,
                        touching.TryGetValue(s.Info.StorageName, out int n) ? n : 0, touching.ContainsKey(s.Info.StorageName) ? "" : "  <- does not touch the base");
                ok &= changed <= Math.Max(5, blocks / 200);
            }
            Console.WriteLine(ok ? "verify: PASSED" : "verify: FAILED");
            return ok;
        }

        private static bool IsOre(byte material)
        {
            var def = MyDefinitionManager.Static.GetVoxelMaterialDefinition(material);
            return def != null && !string.IsNullOrEmpty(def.MinedOre) && def.MinedOre != "Stone" && def.MinedOre != "Ice";
        }

        /// <summary>Any solid voxel within 3 m of source-local point l?</summary>
        private static bool Near(Baker.Source s, Vector3D l, MyStorageData scratch)
        {
            var c = new Vector3I((int)Math.Round(l.X), (int)Math.Round(l.Y), (int)Math.Round(l.Z));
            var min = Vector3I.Max(c - 3, Vector3I.Zero);
            var max = Vector3I.Min(c + 3, s.Size - 1);
            if (min.X > max.X || min.Y > max.Y || min.Z > max.Z)
                return false;
            scratch.Resize(min, max);
            s.Storage.ReadRange(scratch, MyStorageDataTypeFlags.Content, 0, min, max);
            int n = scratch.SizeLinear / scratch.StepLinear;
            for (int i = 0; i < n; i++)
                if (scratch.Content(i) >= 128)
                    return true;
            return false;
        }

        // ------------------------------------------------------------------ dump-blocks

        /// <summary>
        /// Writes every cube block definition as JSON in the layout of the AI Spaceship
        /// Generator's block_definitions.json (what its iv4XR "Definitions.BlockDefinitions" call
        /// returned): key "TypeId_Subtype" -> cube_size, size, mass, definition_id, mountpoints.
        /// Mass and mount points (including the auto-generated full-face ones) come from the
        /// game's own MyCubeBlockDefinition.Init. With --world, that world's mods are included.
        /// </summary>
        private static int DumpBlocks(string outPath, string[] rest)
        {
            WorldReader world = null;
            for (int i = 0; i < rest.Length; i++)
                if (rest[i] == "--world" && i + 1 < rest.Length)
                    world = WorldReader.Load(rest[++i], readGrids: false);
            StartEngine(world, world == null);

            var c = System.Globalization.CultureInfo.InvariantCulture;
            string F(float v) => v.ToString("R", c);
            string V3(Vector3 v) => "{\"X\": " + F(v.X) + ", \"Y\": " + F(v.Y) + ", \"Z\": " + F(v.Z) + "}";
            string V3I(Vector3I v) => "{\"X\": " + v.X + ", \"Y\": " + v.Y + ", \"Z\": " + v.Z + "}";
            string B(bool b) => b ? "true" : "false";
            string S(string s) => JsonText.Str(s);

            var sb = new System.Text.StringBuilder("{");
            int n = 0;
            foreach (var def in MyDefinitionManager.Static.GetAllDefinitions().OfType<MyCubeBlockDefinition>()
                .OrderBy(d => d.Id.TypeId.ToString()).ThenBy(d => d.Id.SubtypeName))
            {
                string typeId = def.Id.TypeId.ToString();
                string subtype = def.Id.SubtypeName ?? "";
                if (n++ > 0)
                    sb.Append(", ");
                sb.Append(S(typeId + "_" + subtype)).Append(": {");
                sb.Append("\"cube_size\": ").Append(S(def.CubeSize.ToString()));
                sb.Append(", \"size\": ").Append(V3I(def.Size));
                sb.Append(", \"mass\": ").Append(F(def.Mass));
                sb.Append(", \"definition_id\": {\"Id\": ").Append(S(typeId)).Append(", \"Type\": ").Append(S(subtype)).Append("}");
                sb.Append(", \"mountpoints\": [");
                var mps = def.MountPoints ?? new MyCubeBlockDefinition.MountPoint[0];
                for (int i = 0; i < mps.Length; i++)
                {
                    var mp = mps[i];
                    if (i > 0)
                        sb.Append(", ");
                    sb.Append("{\"Normal\": ").Append(V3I(mp.Normal))
                      .Append(", \"Start\": ").Append(V3(mp.Start))
                      .Append(", \"End\": ").Append(V3(mp.End))
                      .Append(", \"Enabled\": ").Append(B(mp.Enabled))
                      .Append(", \"Default\": ").Append(B(mp.Default))
                      .Append(", \"PressurizedWhenOpen\": ").Append(B(mp.PressurizedWhenOpen))
                      .Append(", \"ExclusionMask\": ").Append(mp.ExclusionMask)
                      .Append(", \"PropertiesMask\": ").Append(mp.PropertiesMask).Append("}");
                }
                sb.Append("]}");
            }
            sb.Append("}");
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine("wrote {0} block definitions to {1}", n, outPath);
            return 0;
        }

        // ------------------------------------------------------------------ diag

        /// <summary>Checks the engine's asteroid materials and generates fresh asteroids to count ore,
        /// to tell an ore-free source rock from ore the offline engine failed to generate.</summary>
        private static int Diag(List<float> sizes)
        {
            StartEngine(null, true);
            foreach (var m in MyDefinitionManager.Static.GetVoxelMaterialDefinitions())
                if (m.SpawnsInAsteroids)
                    Console.WriteLine("  asteroid material {0,-16} ore {1,-10} rare {2}", m.Id.SubtypeName, m.MinedOre, m.IsRare);
            var data = new MyStorageData();
            foreach (float size in sizes)
            foreach (int seed in new[] { 1, 42, 1804420056, 123456 })
            {
                Sandbox.Game.World.MySession.Static.Settings.VoxelGeneratorVersion = 4;
                var create = typeof(MyStorageBase).Assembly.GetType("Sandbox.Game.Gui.MyGuiScreenDebugSpawnMenu")
                    .GetMethod("CreateProceduralAsteroidStorage", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                var storage = (MyStorageBase)create.Invoke(null, new object[] { seed, size, seed });
                var ores = new Dictionary<string, long>();
                long solid = 0;
                Vector3I c0;
                for (c0.X = 0; c0.X < storage.Size.X; c0.X += 64)
                    for (c0.Y = 0; c0.Y < storage.Size.Y; c0.Y += 64)
                        for (c0.Z = 0; c0.Z < storage.Size.Z; c0.Z += 64)
                        {
                            var c1 = Vector3I.Min(c0 + 63, storage.Size - 1);
                            data.Resize(c0, c1);
                            storage.ReadRange(data, MyStorageDataTypeFlags.ContentAndMaterial, 0, c0, c1);
                            int n = data.SizeLinear / data.StepLinear;
                            for (int i = 0; i < n; i++)
                            {
                                if (data.Content(i) < 128) continue;
                                solid++;
                                var def = MyDefinitionManager.Static.GetVoxelMaterialDefinition(data.Material(i));
                                string k = def?.Id.SubtypeName ?? "?";
                                ores[k] = ores.TryGetValue(k, out long v) ? v + 1 : 1;
                            }
                        }
                Console.WriteLine("size {3} seed {0}: solid {1}; {2}", seed, solid, string.Join(", ", ores.OrderByDescending(p => p.Value).Select(p => p.Key + " " + (p.Value * 100.0 / Math.Max(1, solid)).ToString("0.###") + "%")), size);
            }
            return 0;
        }

        // ------------------------------------------------------------------ probe

        private static int Probe(string file)
        {
            StartEngine(null, true);
            var sw = Stopwatch.StartNew();
            var storage = MyStorageBase.LoadFromFile(file, null, false, false);
            Console.WriteLine("loaded {0}: size {1}, provider {2} ({3:F1} s)", Path.GetFileName(file), storage.Size,
                storage.DataProvider?.GetType().Name ?? "none", sw.Elapsed.TotalSeconds);
            // Full-resolution material count, read in 64^3 chunks.
            long full = 0, partial = 0, cells = 0;
            var materials = new Dictionary<byte, long>();
            var data = new MyStorageData();
            Vector3I c0;
            for (c0.X = 0; c0.X < storage.Size.X; c0.X += 64)
                for (c0.Y = 0; c0.Y < storage.Size.Y; c0.Y += 64)
                    for (c0.Z = 0; c0.Z < storage.Size.Z; c0.Z += 64)
                    {
                        var c1 = Vector3I.Min(c0 + 63, storage.Size - 1);
                        data.Resize(c0, c1);
                        storage.ReadRange(data, MyStorageDataTypeFlags.ContentAndMaterial, 0, c0, c1);
                        int n = data.SizeLinear / data.StepLinear;
                        cells += n;
                        for (int i = 0; i < n; i++)
                        {
                            byte c = data.Content(i);
                            if (c < 128) continue;
                            if (c == 255) full++; else partial++;
                            byte m = data.Material(i);
                            materials[m] = materials.TryGetValue(m, out long k) ? k + 1 : 1;
                        }
                    }
            Console.WriteLine("LOD0: {0} voxels, solid {1} (full {2}, partial {3}) in {4:F1} s", cells, full + partial, full, partial, sw.Elapsed.TotalSeconds);
            foreach (var pair in materials.OrderByDescending(p => p.Value))
                Console.WriteLine("  {0,-16} {1}", MyDefinitionManager.Static.GetVoxelMaterialDefinition(pair.Key)?.Id.SubtypeName ?? "#" + pair.Key, pair.Value);
            return 0;
        }
    }
}
