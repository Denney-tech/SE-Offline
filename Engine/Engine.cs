using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using Sandbox;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.World;
using VRage.Collections;
using SpaceEngineers.Game;
using VRage;
using VRage.FileSystem;
using VRage.Game;
using VRage.Game.ObjectBuilder;
using VRage.Plugins;
using VRage.Utils;

namespace SEOffline
{
    /// <summary>
    /// Brings up just enough of Space Engineers to load voxel storages (including seed-based
    /// asteroids) and read them: game settings, the file system, object-builder types, a stand-in
    /// MySandboxGame and MySession, and the definition manager. No Steam, no render, no physics.
    /// </summary>
    public static class Engine
    {
        public static bool Trace = Environment.GetEnvironmentVariable("BAKER_TRACE") == "1";
        private static void Step(string s) { if (Trace) { Console.Error.WriteLine("[step] " + s); Console.Error.Flush(); } }

        public static string Bin64 { get; private set; }
        public static string ContentPath { get; private set; }

        public static void ResolveGameAssemblies(string bin64)
        {
            Bin64 = bin64;
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                var file = Path.Combine(Bin64, new AssemblyName(args.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            // Native dependencies (e.g. VRage.Native.dll) are found through PATH.
            Environment.SetEnvironmentVariable("PATH", Bin64 + ";" + Environment.GetEnvironmentVariable("PATH"));
        }

        public static void Start(string logDir, MyObjectBuilder_SessionSettings settings)
        {
            RouteAssertsToStderr();
            ContentPath = Path.GetFullPath(Path.Combine(Bin64, "..", "Content"));
            Step("ContentPath = Path.GetFullPath(Path.Combine(Bin64, '..', 'Content'));");
            Directory.CreateDirectory(logDir);
            Step("Directory.CreateDirectory(logDir);");

            SpaceEngineersGame.SetupBasicGameInfo();
            Step("SpaceEngineersGame.SetupBasicGameInfo();");
            // As MyCommonProgramStartup's constructor does; plugins read it in Init.
            int? gameVersion = MyPerGameSettings.BasicGameInfo.GameVersion;
            MyFinalBuildConstants.APP_VERSION = gameVersion.HasValue ? (VRage.Utils.MyVersion)gameVersion.Value : null;
            SpaceEngineersGame.SetupPerGameSettings();
            Step("SpaceEngineersGame.SetupPerGameSettings();");

            MyFileSystem.ExePath = Bin64;
            Step("MyFileSystem.ExePath = Bin64;");
            MyFileSystem.Reset();
            Step("MyFileSystem.Reset();");
            MyFileSystem.Init(ContentPath, logDir);
            Step("MyFileSystem.Init(ContentPath, logDir);");

            // The log checks its path through MyFileSystem, so it can only start after Init.
            MyLog.Default = MySandboxGame.Log;
            MySandboxGame.Log.Init(Path.Combine(logDir, "SEOffline.log"), new System.Text.StringBuilder("SEOffline"));
            Step("log started");

            // The real Windows platform layer: its constructor builds wrappers only (no window,
            // no render device). It registers its own debug listener, so ours goes back on after.
            VRage.Platform.Windows.MyVRageWindows.Init("SEOffline", MySandboxGame.Log, logDir, false, performInit: true);
            RouteAssertsToStderr();
            Step("platform up");

            // Definitions such as fonts talk to the render proxy; the null renderer answers them.
            VRageRender.MyRenderProxy.Initialize(new ListeningRender());

            ParallelTasks.Parallel.Scheduler = new ParallelTasks.PrioritizedScheduler(Math.Max(Environment.ProcessorCount / 2, 1), amd: true, setup: null);
            Step("ParallelTasks.Parallel.Scheduler = new ParallelTasks.PrioritizedSchedu");

            CreateStandInGame();
            Step("CreateStandInGame();");
            RegisterAssemblies();
            Step("RegisterAssemblies();");
            MyGlobalTypeMetadata.Static.Init(loadSerializersAsync: false);
            Step("MyGlobalTypeMetadata.Static.Init(loadSerializersAsync: false);");

            CreateStandInSession(settings);
            Step("CreateStandInSession(settings);");

            // Definitions are loaded by the caller with LoadDefinitions(mods), once mods are known.
            Step("MyDefinitionManager.Static.LoadData(new List<MyObjectBuilder_Checkpoin");
        }

        /// <summary>
        /// The file-loading half of MyDefinitionManager.LoadData. LoadData itself then post-processes
        /// (UI, sounds, blocks, LCD textures), which needs a real game; the one post-process step
        /// voxels need, InitVoxelMaterials (material indices), is run on its own. Voxel materials
        /// are only read while MySandboxGame.Static is set, which is why the stand-in game exists.
        /// </summary>
        public static void LoadDefinitions(List<MyModContext> mods)
        {
            var dm = MyDefinitionManager.Static;
            var type = typeof(MyDefinitionManager);
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

            MySandboxGame.WaitForPreload();
            type.GetProperty("Loading").SetValue(dm, true);

            var setType = type.GetNestedType("DefinitionSet", BindingFlags.NonPublic);
            var sets = (System.Collections.IDictionary)type.GetField("m_modDefinitionSets", Any).GetValue(dm);
            // the base game (its key is the empty path), then each mod not loaded yet: one definition set apiece
            var contexts = new[] { MyModContext.BaseGame }.Concat(mods.Where(m => !sets.Contains(m.ModPath)).GroupBy(m => m.ModPath).Select(g => g.First())).ToList();
            var setList = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(setType));
            foreach (string path in contexts.Select((m, i) => i == 0 ? "" : m.ModPath))
                setList.Add(sets[path] ?? (sets[path] = Activator.CreateInstance(setType, true)));

            try
            {
                type.GetMethod("LoadDefinitions", Any, null, new[] { typeof(List<MyModContext>), setList.GetType() }, null)
                    .Invoke(dm, new object[] { contexts, setList });
                dm.InitVoxelMaterials();
            }
            finally
            {
                type.GetProperty("Loading").SetValue(dm, false);
            }
        }

        /// <summary>What the game takes from the definitions into a session, taken again: after they were loaded anew in one.</summary>
        internal static void RenewSession()
        {
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            TakeEnvironment();
            typeof(MyDefinitionManager).GetMethod("LoadPostProcess", Any).Invoke(MyDefinitionManager.Static, null);
            // the components go and come back, as between two worlds: the game definition says which there are
            var data = typeof(VRage.Game.Components.MySessionComponentBase).GetMethod("UnloadData", Any, null, Type.EmptyTypes, null);
            foreach (var c in Enumerable.Reverse(Components(MySession.Static)))
            {
                try { data.Invoke(c, null); }
                catch (TargetInvocationException e) { Step("component " + c.GetType().Name + " unloading: " + e.InnerException.GetType().Name); }
            }
            MySession.Static.UnloadDataComponents(beforeLoadWorld: true);
            LoadComponents(MySession.Static);
        }

        /// <summary>The session components that have loaded once: some never do without a running game, which is no news.</summary>
        static readonly HashSet<Type> s_loaded = new HashSet<Type>();

        internal static List<VRage.Game.Components.MySessionComponentBase> Components(MySession session)
        {
            var all = (System.Collections.IEnumerable)typeof(MySession).GetField("m_sessionComponents", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(session);
            all.GetType().GetMethod("ApplyChanges").Invoke(all, null);
            return ((IEnumerable<KeyValuePair<Type, VRage.Game.Components.MySessionComponentBase>>)all).Select(x => x.Value).ToList();
        }

        /// <summary>The session components blocks lean on (lights, timers, antennas ...): registered as the game registers them, each
        /// one's data loaded on its own, so one that needs a running game doesn't stop the rest.</summary>
        static void LoadComponents(MySession session)
        {
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            if (MySector.MainCamera == null)                      // (MySector's unloading drops it)
                typeof(MySector).GetProperty("MainCamera").SetValue(null,
                    new VRage.Game.Utils.MyCamera(1f, new VRageRender.MyViewport(0, 0, 1920, 1080)));
            typeof(MySession).GetMethod("LoadGameDefinition", Any, null, new[] { typeof(MyDefinitionId?) }, null)
                .Invoke(session, new object[] { null });          // the game's default
            foreach (var c in Components(session))
            {
                try
                {
                    c.LoadData();
                    s_loaded.Add(c.GetType());
                }
                catch (Exception e)
                {
                    Step("component " + c.GetType().Name + ": " + e.GetType().Name + " " + (e.StackTrace ?? "").Split('\n')[0].Trim());
                    if (s_loaded.Contains(c.GetType()))
                        Console.Error.WriteLine("the game's {0} didn't load again after a change of mods, so blocks that lean on it may not act as they did: {1}: {2}", c.GetType().Name, e.GetType().Name, e.Message);
                }
            }
            session.GetComponent<Sandbox.Game.SessionComponents.Clipboard.MyClipboardComponent>()?.Init(null);     // projectors
            if (session.ScriptManager == null)                    // the screens' built-in scripts; a mod's own aren't compiled
                session.ScriptManager = new MyScriptManager();
            Sandbox.Game.GameSystems.TextSurfaceScripts.MyTextSurfaceScriptFactory.LoadScripts();
            // path recorders listen to the player's toolbar: an empty one
            var bar = typeof(Sandbox.Game.Screens.Helpers.MyToolbarComponent);
            var at = bar.GetField("m_instance", Any | BindingFlags.Static);
            if (at.GetValue(null) == null)
                at.SetValue(null, FormatterServices.GetUninitializedObject(bar));
            bar.GetField("m_currentToolbar", Any).SetValue(at.GetValue(null), new Sandbox.Game.Screens.Helpers.MyToolbar(MyToolbarType.Ship));
        }

        /// <summary>The environment: speed caps (MyGridPhysics) among much else.</summary>
        static void TakeEnvironment() =>
            MySector.EnvironmentDefinition = MyDefinitionManager.Static.GetDefinition<MyEnvironmentDefinition>(MyStringHash.GetOrCompute("Default"));

        /// <summary>Game code uses Debug.Assert/Fail; the default listener opens modal
        /// Abort/Retry/Ignore dialogs. Failed asserts go to stderr instead (App.config also disables the UI). A host's own listeners
        /// stay, its default one (it may write a log file) without the dialogs; what the host traces goes to those only.</summary>
        private static void RouteAssertsToStderr()
        {
            var listeners = System.Diagnostics.Trace.Listeners;
            s_hosts = s_hosts ?? listeners.Cast<System.Diagnostics.TraceListener>().ToArray();
            foreach (var l in s_hosts.OfType<System.Diagnostics.DefaultTraceListener>())
                l.AssertUiEnabled = false;
            listeners.Clear();
            listeners.AddRange(s_hosts);
            listeners.Add(new StderrTraceListener());
        }

        static System.Diagnostics.TraceListener[] s_hosts;      // the listeners there before the engine

        /// <summary>The game registers its own assemblies (MySandboxGame.RegisterAssemblies, with no command line).</summary>
        private static void RegisterAssemblies() =>
            typeof(MySandboxGame).GetMethod("RegisterAssemblies", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(MySandboxGame.Static, new object[] { new string[0] });

        /// <summary>MySandboxGame without running its constructor (which creates windows and render).</summary>
        private static void CreateStandInGame()
        {
            var game = (MySandboxGame)FormatterServices.GetUninitializedObject(typeof(MySandboxGame));
            var invokeData = typeof(MySandboxGame).GetNestedType("MyInvokeData", BindingFlags.NonPublic);
            var queueType = typeof(MyConcurrentQueue<>).MakeGenericType(invokeData);
            foreach (var name in new[] { "m_invokeQueue", "m_invokeQueueExecuting" })
            {
                var field = typeof(MySandboxGame).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
                field?.SetValue(game, Activator.CreateInstance(queueType, 32));
            }
            MySandboxGame.Static = game;
        }

        /// <summary>
        /// The game's own MySession (its real constructor; no world, no components loaded) in place of the stand-in,
        /// for commands that bring up live grids (GridScene). Call after LoadDefinitions. A process has one: with one up already, by
        /// Headless.Use or an earlier call, this does nothing, and that one's settings stay.
        /// </summary>
        public static void CreateRealSession(MyObjectBuilder_SessionSettings settings)
        {
            if (s_real)
                return;
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var f = typeof(MySession).GetField("m_static", BindingFlags.NonPublic | BindingFlags.Static);
            // the null online service, as the game's own MyExternalAppBase.Run (its editors' host) adds it
            VRage.MyServiceManager.Instance.AddService((VRage.GameServices.IMyGameService)new VRage.GameServices.MyNullGameService());
            VRage.MyServiceManager.Instance.AddService((VRage.GameServices.IMyUGCService)new VRage.GameServices.MyNullUGCService());
            var session = (MySession)typeof(MySession).GetConstructor(Any, null, Type.EmptyTypes, null).Invoke(null);
            session.Settings = settings;
            f.SetValue(null, session);
            TakeEnvironment();
            if (MySandboxGame.Config == null)                     // the defaults, in memory: never loaded or saved
                MySandboxGame.Config = new Sandbox.Engine.Utils.MyConfig("SEOffline.cfg");
            WheelBench.StartHavok();                              // some blocks (sensors) make physics shapes on Init
            ParallelTasks.Parallel.StartOnEachWorker(() => Havok.HkBaseSystem.InitThread(System.Threading.Thread.CurrentThread.Name));
            // the post-processing LoadDefinitions leaves out: block groups, variant groups, merged sets, skins' render data
            typeof(MyDefinitionManager).GetMethod("LoadPostProcess", Any).Invoke(MyDefinitionManager.Static, null);
            LoadComponents(session);
            s_real = true;
        }

        static bool s_real;

        /// <summary>MySession with only Settings filled: the asteroid generator reads
        /// DepositsCountCoefficient, DepositSizeDenominator and VoxelGeneratorVersion from it.</summary>
        private static void CreateStandInSession(MyObjectBuilder_SessionSettings settings)
        {
            var session = (MySession)FormatterServices.GetUninitializedObject(typeof(MySession));
            session.Settings = settings;
            // The Static setter also flags MyVRage.Platform, which is never created here.
            typeof(MySession).GetField("m_static", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, session);
        }
    }
}
