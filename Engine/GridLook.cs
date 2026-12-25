using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.EntityComponents;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.Models;
using VRage.Utils;
using VRageMath;
using VRageRender;
using VRageRender.Messages;

namespace SEOffline
{
    /// <summary>The null renderer, passing on what the game tells it while someone listens.</summary>
    public class ListeningRender : MyNullRender, IMyRender
    {
        public static Action<MyRenderMessageBase> Heard;

        void IMyRender.EnqueueMessage(MyRenderMessageBase message, bool limitMaxQueueSize)
        {
            Heard?.Invoke(message);
            message.Dispose();
        }
    }

    /// <summary>
    /// grid-look OUT.json FILE.sbc [--mod DIR|ID]...: how the game draws a blueprint's grids, read off live grids
    /// (GridScene) after the game's own updates; nothing is worked out here.
    ///   grids: [{
    ///     models, skins   the tables the rows below index
    ///     tiles   [[model, skin, the pose (9: right, up, backward as rows; 3: position, metres in the grid), paint h, s, v,
    ///              pattern x, y, width, height]]: the armour's visible face tiles (MyCubeGrid.UpdateParts, GetCubeParts)
    ///     edges   the same without a pattern: its visible edges (MyCubeGridRenderCell)
    ///     blocks  {"x,y,z" (the block's min cell): {
    ///         "tiles": true                 drawn by the rows above instead of its own model
    ///         "stage": [model, fwd, up]     part built: the construction model it shows (MySlimBlock.CalculateCurrentModel)
    ///         "parts": {path: 16 floats}    moving parts away from their model's own pose: their place in the parent part
    ///         "lit": {auto, on, offline: {material: [r, g, b, emissivity]}}   the materials the game lights: with the
    ///                 blueprint's own switches and power, everything on and powered, and nothing powered
    ///         "screens": {on, offline: {material: index in pictures}}}}      what its screens show
    ///   }]
    ///   pictures, fonts, screen_materials     ScreenLook.cs
    /// --powered 0|1: whether the design has power at all (auto; default 1)
    /// </summary>
    public static class GridLook
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        /// <summary>The world to look in: creative (nothing waits for air or fuel), and any power source feeds everything.</summary>
        public static MyObjectBuilder_SessionSettings Settings() => new MyObjectBuilder_SessionSettings
        {
            GameMode = VRage.Library.Utils.MyGameModeEnum.Creative, SimplifiedSimulation = true, EnableEconomy = true,
        };

        /// <summary>
        /// serve [--mod DIR|ID]...: the engine kept up, answering requests on stdin, one a line, fields apart by tabs:
        ///     look OUT.json FILE.sbc 0|1        grid-look, the last field --powered's
        /// Each is answered by a line "@ok ..." or "@error ..." (any other line is the engine talking); the end of
        /// stdin ends it.
        /// </summary>
        public static int Serve()
        {
            Console.WriteLine("@ok ready");
            for (string line; (line = Console.ReadLine()) != null;)
            {
                var a = line.Split('\t');
                try
                {
                    if (a[0] != "look" || a.Length != 4)
                        throw new Exception("unknown request " + a[0]);
                    Run(a[1], a[2], a[3] != "0");
                    Console.WriteLine("@ok " + a[1]);
                }
                catch (Exception e)
                {
                    Console.WriteLine("@error " + e.GetType().Name + ": " + e.Message.Replace("\r", "").Replace("\n", " / "));
                }
            }
            return 0;
        }

        public static int Run(string outPath, string path, bool powered)
        {
            var sb = new StringBuilder("{\"grids\": [");
            var held = new Dictionary<uint, Dictionary<string, (Color, float)>>();
            var screens = new ScreenLook();
            void Glow(uint id, string material, Color? color, float? glow)      // the renderer keeps the last it was told
            {
                if (material == null || (color == null && glow == null))
                    return;
                if (!held.TryGetValue(id, out var of))
                    held[id] = of = new Dictionary<string, (Color, float)>();
                if (!of.TryGetValue(material, out var had))
                    had = (Color.White, 1f);                                // MyModelProperties' defaults
                of[material] = (color ?? had.Item1, glow ?? had.Item2);
            }
            ListeningRender.Heard = message =>
            {
                if (message is MyRenderMessageUpdateColorEmissivity c)
                    Glow(c.ID, c.MaterialName.String, c.DiffuseColor, c.Emissivity);
                else if (message is MyRenderMessageUpdateModelProperties p)
                    Glow(p.ID, p.MaterialName.String, p.DiffuseColor, p.Emissivity);
                screens.Hear(message);
            };
            var grids = new List<MyCubeGrid>();
            int i = 0;
            try
            {
                GridScene.Scene(GridScene.Read(path), grids);
                var lit = Lights(grids, held, screens, powered);
                foreach (var grid in grids)
                {
                    if (i++ > 0)
                        sb.Append(",\n");
                    One(sb, grid, lit);
                }
            }
            finally
            {
                ListeningRender.Heard = null;
                GridScene.Leave(grids);
            }
            File.WriteAllText(outPath, sb.Append("],\n").Append(screens.Json()).Append("}\n").ToString());
            Console.WriteLine("wrote {0} grids to {1}", i, outPath);
            return 0;
        }

        class Table
        {
            public readonly List<string> Rows = new List<string>();
            readonly Dictionary<string, int> m_at = new Dictionary<string, int>();
            public int this[string s]
            {
                get
                {
                    s = s ?? "";
                    if (!m_at.TryGetValue(s, out int i))
                    {
                        m_at[s] = i = Rows.Count;
                        Rows.Add(s);
                    }
                    return i;
                }
            }
        }

        static void One(StringBuilder sb, MyCubeGrid grid, Dictionary<MyCubeBlock, string> lit)
        {
            grid.UpdateDirty(null, immediate: true);
            var models = new Table();
            var skins = new Table();
            var tiles = new List<string>();
            var edges = new List<string>();
            var blocks = new List<string>();
            var cells = grid.RenderData.Cells.Values.ToList();
            var names = new List<string>();
            var mats = new List<MatrixD>();
            var offs = new List<Vector4UByte>();
            foreach (var b in grid.CubeBlocks)
            {
                var facts = new List<string>();
                if (b.BlockDefinition.CubeDefinition != null && b.ShowParts && grid.TryGetCube(b.Position, out MyCube cube))
                {
                    facts.Add("\"tiles\": true");
                    b.Orientation.GetMatrix(out Matrix rot);
                    MyCubeGrid.GetCubeParts(b.BlockDefinition, b.Position, rot, grid.GridSize, names, mats, new List<Vector3>(), offs, true);
                    for (int p = 0; p < cube.Parts.Length; p++)
                    {
                        var part = cube.Parts[p];
                        if (cells.Any(c => c.HasCubePart(part)))
                            tiles.Add("[" + models[part.Model.AssetName] + "," + skins[b.SkinSubtypeId.String] + "," + Pose(part.InstanceData.LocalMatrix)
                                + "," + Row(b.ColorMaskHSV) + "," + offs[p].X + "," + offs[p].Y + "," + offs[p].Z + "," + offs[p].W + "]");
                    }
                }
                else if (b.BuildLevelRatio < 1f)
                {
                    string model = b.CalculateCurrentModel(out Matrix o);
                    if (model != null && model != b.BlockDefinition.Model)
                        facts.Add("\"stage\": [" + Str(model) + ", " + Str(Base6Directions.GetClosestDirection(o.Forward).ToString()) + ", "
                            + Str(Base6Directions.GetClosestDirection(o.Up).ToString()) + "]");
                }
                if (b.FatBlock != null)
                {
                    var parts = new List<string>();
                    if (b.FatBlock.Subparts != null && b.FatBlock.Subparts.Count > 0)
                    {
                        Call(b.FatBlock, "UpdateDoorPosition", "UpdateSlidingDoorsPosition", "UpdateAnimation", "RotateModels");
                        Parts(b.FatBlock, "", parts);
                    }
                    if (parts.Count > 0)
                        facts.Add("\"parts\": {" + string.Join(", ", parts) + "}");
                    if (lit.TryGetValue(b.FatBlock, out string l))
                        facts.Add(l);
                }
                if (facts.Count > 0)
                    blocks.Add(Str(b.Min.X + "," + b.Min.Y + "," + b.Min.Z) + ": {" + string.Join(", ", facts) + "}");
            }
            foreach (var cell in cells)
            {
                typeof(MyCubeGridRenderCell).GetMethod("UpdateDirtyEdges", Any).Invoke(cell, null);
                foreach (var kv in (IEnumerable)typeof(MyCubeGridRenderCell).GetField("m_edgesToRender", Any).GetValue(cell))
                {
                    object data = kv.GetType().GetProperty("Value").GetValue(kv);
                    var info = (MyFourEdgeInfo)data.GetType().GetField("EdgeInfo").GetValue(data);
                    int id = (int)data.GetType().GetField("ModelId").GetValue(data);
                    info.GetNormalInfo(info.FirstAvailable, out Color color, out var skin, out _, out _, out _);
                    var packed = info.LocalOrthoMatrix;
                    Vector4.UnpackOrthoMatrix(ref packed, out Matrix m);
                    edges.Add("[" + models[MyModel.GetById(id)] + "," + skins[skin.String] + "," + Pose(m) + "," + Row(color.ColorToHSVDX11()) + "]");
                }
            }
            sb.Append("{\"name\": ").Append(Str(grid.DisplayName ?? "")).Append(", \"models\": [").Append(string.Join(", ", models.Rows.Select(Str)))
              .Append("], \"skins\": [").Append(string.Join(", ", skins.Rows.Select(Str))).Append("],\n\"tiles\": [").Append(string.Join(",", tiles))
              .Append("],\n\"edges\": [").Append(string.Join(",", edges)).Append("],\n\"blocks\": {").Append(string.Join(",\n", blocks)).Append("}}");
        }

        /// <summary>Runs an object's own methods of these names, wherever its class or a base class declares them.</summary>
        static void Call(object o, params string[] names)
        {
            foreach (var name in names)
            {
                var done = new HashSet<string>();
                for (var t = o.GetType(); t != null && t != typeof(object); t = t.BaseType)
                    foreach (var m in t.GetMethods(Any).Where(x => x.Name == name && !x.IsStatic && !x.IsAbstract))
                    {
                        if (m.IsVirtual && !done.Add(m.ToString()))
                            continue;                             // (the override ran)
                        var args = m.GetParameters();
                        if (args.Any(a => a.ParameterType != typeof(bool)))
                            continue;
                        try { m.Invoke(o, args.Select(a => (object)true).ToArray()); }
                        catch (TargetInvocationException e)
                        {
                            if (Engine.Trace)
                                Console.Error.WriteLine("{0}.{1}: {2}", o.GetType().Name, name, e.InnerException);
                        }
                    }
            }
        }

        static void Parts(MyEntity e, string under, List<string> rows)
        {
            if (e.Subparts == null)
                return;
            foreach (var s in e.Subparts)
            {
                var now = s.Value.PositionComp.LocalMatrixRef;
                var model = e.Model;
                bool moved = true;
                if (model?.Dummies != null && model.Dummies.TryGetValue("subpart_" + s.Key, out VRageRender.Import.MyModelDummy d))
                {
                    var own = Matrix.Normalize(d.Matrix);
                    moved = !now.EqualsFast(ref own, 0.0001f);
                }
                if (moved)
                    rows.Add(Str(under + s.Key) + ": [" + string.Join(", ", new[] { now.M11, now.M12, now.M13, now.M14, now.M21, now.M22, now.M23, now.M24,
                        now.M31, now.M32, now.M33, now.M34, now.M41, now.M42, now.M43, now.M44 }.Select(F)) + "]");
                Parts(s.Value, under + s.Key + "/", rows);
            }
        }

        /// <summary>
        /// What the renderer holds of each block's materials once the game has run its first updates, in each mode in turn.
        /// The updates are the game's own, in its order: the power, the grids' systems, each block's first frame.
        /// </summary>
        static Dictionary<MyCubeBlock, string> Lights(List<MyCubeGrid> grids, Dictionary<uint, Dictionary<string, (Color, float)>> held, ScreenLook screens, bool powered)
        {
            var fat = grids.SelectMany(g => g.GetFatBlocks()).ToList();
            var modes = fat.ToDictionary(b => b, b => new List<string>());
            var shows = new Dictionary<MyCubeBlock, Dictionary<string, int>[]>();
            var on = fat.OfType<MyFunctionalBlock>().ToDictionary(b => b, b => b.Enabled);
            // the design's own electricity sources come off the grids' distributors; one that covers any need stands in while the
            // mode has power. The game's own distributor hands it out ("simplified simulation": any source feeds everything).
            var electricity = MyResourceDistributorComponent.ElectricityId;
            var producers = new HashSet<MyFunctionalBlock>();
            var sources = new Dictionary<MyResourceDistributorComponent, MyResourceSourceComponent>();
            foreach (var g in grids)
            {
                var net = g.GridSystems.ResourceDistributor;
                g.GridSystems.UpdatePower();
                foreach (var b in g.GetFatBlocks())
                    if (b.Components.TryGet(out MyResourceSourceComponent own) && own.ResourceTypes.Contains(electricity))
                    {
                        Try(b, () => net.RemoveSource(own));
                        if (b is MyFunctionalBlock f)
                            producers.Add(f);
                    }
                if (sources.ContainsKey(net))
                    continue;
                var any = new MyResourceSourceComponent();
                any.Init(MyStringHash.GetOrCompute("Reactors"), new MyResourceSourceInfo { ResourceTypeId = electricity, DefinedOutput = 1e9f, IsInfiniteCapacity = true });

                any.Grid = g;
                sources[net] = any;
            }
            bool fed = false;
            try
            {
                foreach (var (name, all, power) in new[] { ("", false, powered), ("auto", false, powered), ("on", true, true), ("offline", false, false) })
                {
                    foreach (var b in on)
                    {
                        bool want = (all || b.Value) && (power || !producers.Contains(b.Key));                // (no power: its producers are off)
                        Try(b.Key, () => { if (b.Key.Enabled != want) b.Key.Enabled = want; });
                    }
                    if (power != fed)
                        foreach (var net in sources)
                            if (power) net.Key.AddSource(net.Value);
                            else net.Key.RemoveSource(net.Value);
                    fed = power;
                    for (int pass = 0; pass < 2; pass++)                                                  // (a need changes once a block works)
                    {
                        foreach (var b in fat)
                            if (b.Components.TryGet(out MyResourceSinkComponent sink))
                                Try(b, sink.Update);
                        foreach (var net in sources.Keys)
                        {
                            net.SetNeedRecomputeAll();
                            net.UpdateBeforeSimulation();
                        }
                        foreach (var g in grids)
                            Call(g.GridSystems.GyroSystem, "RecomputeGyroParameters");
                        foreach (var b in fat)
                            if (b.Components.TryGet(out SpaceEngineers.Game.EntityComponents.Blocks.MyBlockPowerCheckComponent check))
                                Try(b, check.UpdateAfterSimulation100);
                        foreach (var b in fat)
                            Try(b, b.UpdateIsWorking);
                    }
                    foreach (var b in fat)
                    {
                        Try(b, b.UpdateOnceBeforeFrame);
                        if (b.UsesEmissivePreset)
                            Try(b, () => b.CheckEmissiveState(true));
                        for (var t = b.GetType(); t != null; t = t.BaseType)
                            t.GetField("m_currentLightPower", Any)?.SetValue(b, b.IsWorking ? 1f : 0f);       // (faded in, or out)
                        Call(b, "UpdateEmissivity", "UpdateEmissive");
                        for (var t = b.GetType(); t != null; t = t.BaseType)
                            foreach (var f in t.GetFields(Any).Where(x => x.FieldType == typeof(MyLightingLogic)))
                                if (f.GetValue(b) is MyLightingLogic light)
                                    Try(b, () =>
                                    {
                                        light.CurrentLightPower = b.IsWorking ? 1f : 0f;                  // (faded in, or out)
                                        typeof(MyLightingLogic).GetField("m_blinkOn", Any).SetValue(light, true); // (a blinking light: lit)
                                        light.IsEmissiveMaterialDirty = true;
                                        light.UpdateEmissiveMaterial();
                                    });
                    }
                    foreach (var b in fat)
                        Try(b, () => ScreenLook.Update(b));
                    if (name == "")
                        continue;                                                                         // (settling in)
                    foreach (var b in fat)
                    {
                        var now = new SortedDictionary<string, (Color, float)>(StringComparer.Ordinal);
                        Held(b, held, now);
                        if (name != "auto" && screens.Shown(b) is Dictionary<string, int> on_)
                        {
                            if (!shows.TryGetValue(b, out var pair))
                                shows[b] = pair = new Dictionary<string, int>[2];
                            pair[name == "on" ? 0 : 1] = on_;
                        }
                        modes[b].Add(now.Count == 0 ? "null" : "{" + string.Join(", ", now.Select(x => Str(x.Key) + ": [" + F(x.Value.Item1.R / 255f)
                            + ", " + F(x.Value.Item1.G / 255f) + ", " + F(x.Value.Item1.B / 255f) + ", " + F(x.Value.Item2) + "]")) + "}");
                    }
                }
            }
            finally
            {
                ListeningRender.Heard = null;
            }
            string Pictures(Dictionary<string, int> of) => of == null ? "{}" : "{" + string.Join(", ", of.Select(x => Str(x.Key) + ": " + x.Value)) + "}";
            return modes.Where(m => m.Value.Any(x => x != "null") || shows.ContainsKey(m.Key)).ToDictionary(m => m.Key, m =>
                "\"lit\": {\"auto\": " + m.Value[0] + ", \"on\": " + m.Value[1] + ", \"offline\": " + m.Value[2] + "}"
                + (shows.TryGetValue(m.Key, out var p) ? ", \"screens\": {\"on\": " + Pictures(p[0]) + ", \"offline\": " + Pictures(p[1]) + "}" : ""));
        }

        /// <summary>The materials an entity's own render objects hold, over its parts'.</summary>
        static void Held(MyEntity e, Dictionary<uint, Dictionary<string, (Color, float)>> held, IDictionary<string, (Color, float)> now)
        {
            if (e.Subparts != null)
                foreach (var s in e.Subparts.Values)
                    Held(s, held, now);
            foreach (uint id in e.Render?.RenderObjectIDs ?? new uint[0])
                if (id != uint.MaxValue && held.TryGetValue(id, out var of))
                    foreach (var m in of)
                        now[m.Key] = m.Value;
        }

        static void Try(object o, Action a)
        {
            try { a(); }
            catch (Exception e)
            {
                if (Engine.Trace)
                    Console.Error.WriteLine("{0}: {1} {2}", o.GetType().Name, e.GetType().Name, (e.StackTrace ?? "").Split('\n')[0].Trim());
            }
        }

        static string Pose(Matrix m) => string.Join(",", new[] { m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43 }.Select(F));
        static string Row(Vector3 v) => F(v.X) + "," + F(v.Y) + "," + F(v.Z);
        static string F(float f) => Math.Round(f, 5).ToString("R", C);
        internal static string Str(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"";
    }
}
