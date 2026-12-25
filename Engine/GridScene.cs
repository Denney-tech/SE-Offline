using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using VRage.Game;
using VRage.ObjectBuilders;
using VRage.ObjectBuilders.Private;

namespace SEOffline
{
    /// <summary>
    /// Blueprint grids as the game's own live MyCubeGrid objects (nothing is drawn), so a question about a grid is
    /// answered by the game's methods on it. Load leaves a grid outside any scene; Scene brings a whole blueprint in.
    ///   SEOffline grid-probe FILE.sbc     loads each grid and reports what came up
    /// </summary>
    public static class GridScene
    {
        public static MyObjectBuilder_CubeGrid[] Read(string path)
        {
            if (!MyObjectBuilderSerializerKeen.DeserializeXML(path, out MyObjectBuilder_Definitions defs) || defs == null)
                throw new Exception("could not read " + path);
            var bp = defs.ShipBlueprints?.FirstOrDefault();
            if (bp == null)
                throw new Exception("no blueprint in " + path);
            return bp.CubeGrids;
        }

        /// <summary>A grid as the game initialises it, outside any scene (no physics): what a block's definition decides.</summary>
        public static MyCubeGrid Load(MyObjectBuilder_CubeGrid ob, bool physics = false)
        {
            ob.CreatePhysics = physics;
            ob.PersistentFlags &= ~VRage.ObjectBuilders.MyPersistentEntityFlags2.InScene;
            foreach (var b in ob.CubeBlocks)
                Quiet(b);
            var grid = (MyCubeGrid)MyEntities.CreateFromObjectBuilderNoinit(ob);
            grid.IsPreview = !physics;
            try { grid.Init(ob); }
            catch
            {
                Close(grid);                                      // (a half-made grid isn't left to a later request)
                throw;
            }
            return grid;
        }

        /// <summary>
        /// Nothing in a blueprint acts by itself here: scripts are never compiled, and timers, sensors, event controllers
        /// and the like lose their toolbars, so the design stays as it was saved. What only a player presses keeps its own.
        /// </summary>
        static void Quiet(MyObjectBuilder_CubeBlock b)
        {
            if (b is Sandbox.Common.ObjectBuilders.MyObjectBuilder_MyProgrammableBlock pb)
                pb.Program = null;
            if (b is Sandbox.Common.ObjectBuilders.MyObjectBuilder_ButtonPanel || b is Sandbox.Common.ObjectBuilders.MyObjectBuilder_ShipController)
                return;
            foreach (object o in new object[] { b }.Concat((b.ComponentContainer?.Components ?? new List<VRage.Game.ObjectBuilders.ComponentSystem.MyObjectBuilder_ComponentContainer.ComponentData>()).Select(c => (object)c.Component)))
                foreach (var f in o?.GetType().GetFields() ?? new System.Reflection.FieldInfo[0])
                    if (f.FieldType == typeof(MyObjectBuilder_Toolbar))
                        f.SetValue(o, null);
        }

        /// <summary>A blueprint's grids together in a live scene, with physics: joints attach, parts move, lights light.</summary>
        public static void Scene(MyObjectBuilder_CubeGrid[] obs, List<MyCubeGrid> grids)
        {
            MyEntities.RemapObjectBuilderCollection(obs);          // (new ids, as a paste gives them)
            foreach (var ob in obs)
                grids.Add(Load(ob, true));
            foreach (var g in grids)
                MyEntities.Add(g, true);
        }

        /// <summary>The scene emptied again; how many grids the game failed to close.</summary>
        public static int Leave(List<MyCubeGrid> grids)
        {
            int left = grids.Count(g => !Close(g));
            MyEntities.DeleteRememberedEntities();
            return left;
        }

        /// <summary>One block alone on a live grid of its size, at the origin facing Forward, up Up.</summary>
        public static MyCubeGrid Single(Sandbox.Definitions.MyCubeBlockDefinition def)
        {
            var b = (MyObjectBuilder_CubeBlock)MyObjectBuilderSerializerKeen.CreateNewObject(def.Id);
            b.Min = VRageMath.Vector3I.Zero;
            b.BlockOrientation = VRageMath.MyBlockOrientation.Identity;
            var g = new MyObjectBuilder_CubeGrid { GridSizeEnum = def.CubeSize, DisplayName = "single", PositionAndOrientation = VRage.MyPositionAndOrientation.Default };
            g.CubeBlocks.Add(b);
            var grid = Load(g);
            if (grid.CubeBlocks.Count != 1)
                throw new Exception("the game placed no block");
            return grid;
        }

        /// <returns>Whether the game closed it.</returns>
        public static bool Close(MyCubeGrid grid)
        {
            try
            {
                grid.Close();
                return true;
            }
            catch (Exception e)
            {
                if (Engine.Trace) Console.Error.WriteLine("close: " + e);
                return false;
            }
        }

        /// <summary>Every public block, each alone on a grid: which ones the headless game can't bring up, by where.</summary>
        public static int Sweep()
        {
            Engine.CreateRealSession(new MyObjectBuilder_SessionSettings());
            var fails = new SortedDictionary<string, List<string>>();
            int n = 0, ok = 0;
            foreach (var def in Sandbox.Definitions.MyDefinitionManager.Static.GetAllDefinitions().OfType<Sandbox.Definitions.MyCubeBlockDefinition>().ToList())
            {
                n++;
                string why;
                try
                {
                    var grid = Single(def);
                    Close(grid);
                    ok++;
                    continue;
                }
                catch (Exception e)
                {
                    while (e.InnerException != null) e = e.InnerException;
                    why = e.GetType().Name + " " + string.Join(" < ", (e.StackTrace ?? "").Split('\n').Take(3).Select(x => x.Trim().Split('(')[0]));
                }
                if (!fails.TryGetValue(why, out var l)) fails[why] = l = new List<string>();
                l.Add(def.Id.ToString().Replace("MyObjectBuilder_", ""));
            }
            Console.WriteLine("{0} of {1} blocks come up", ok, n);
            foreach (var f in fails.OrderByDescending(x => x.Value.Count))
                Console.WriteLine("  {0,4}  {1}\n        {2}", f.Value.Count, f.Key, string.Join(", ", f.Value.Take(4)));
            return ok == n ? 0 : 3;
        }

        public static int Probe(string path)
        {
            Engine.CreateRealSession(new MyObjectBuilder_SessionSettings());
            int bad = 0;
            var grids = new List<MyCubeGrid>();
            foreach (var ob in Read(path))
            {
                var t = System.Diagnostics.Stopwatch.StartNew();
                int want = ob.CubeBlocks.Count;
                try
                {
                    var g = Load(ob, true);
                    grids.Add(g);
                    MyEntities.Add(g, true);
                    Console.WriteLine("{0}: {1} of {2} blocks, {3} fat, {4} ms", ob.DisplayName, g.CubeBlocks.Count, want,
                        g.GetFatBlocks().Count, t.ElapsedMilliseconds);
                    bad += g.CubeBlocks.Count == want ? 0 : 1;
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine("{0}: {1}", ob.DisplayName, e);
                    bad++;
                }
            }
            int left = Leave(grids);
            if (left > 0)
                Console.Error.WriteLine("{0} of {1} grids couldn't be closed again", left, grids.Count);
            return bad + left == 0 ? 0 : 3;
        }
    }
}
