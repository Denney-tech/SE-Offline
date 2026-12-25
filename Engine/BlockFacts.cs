using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using Sandbox.Game.GameSystems.Conveyors;
using VRage.Game;
using VRage.ObjectBuilders;
using VRage.ObjectBuilders.Private;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    /// dump-block-facts OUT.json [--mod DIR|ID]...: what the game itself answers about each block, asked of a live block
    /// standing alone on a live grid (GridScene), nothing worked out here:
    ///   blocks.KEY = {
    ///     seals        {"x,y,z" (cell from the block's min corner): [the faces that hold air]}, a door closed
    ///                  (MyGridGasSystem.IsAirtightBlock)
    ///     upgrades     [{cell, dir}] its upgrade ports (MyMultilineConveyorEndpoint.GetLinePositions)
    ///     mount        {face: share of the face its mount points cover}, faces with none left out
    ///     components   [[component, count]] in build order
    ///     mirror       its symmetry kind (a key of "mirrors"); mirror_block: the subtype placed on the far side, if another
    ///     name         its display name}
    ///   mirrors.KIND.PLANE["Fwd,Up"] = "Fwd,Up": the pose symmetry mode gives the block across a plane normal to X, Y, Z
    ///                  (MyCubeBuilderGizmo.MirrorGizmoSpace)
    /// </summary>
    public static class BlockFacts
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        public static int Run(string outPath)
        {
            Engine.CreateRealSession(new MyObjectBuilder_SessionSettings());
            var rows = new List<string>();
            var mirrors = new SortedDictionary<string, string>(StringComparer.Ordinal);
            int failed = 0;
            foreach (var def in MyDefinitionManager.Static.GetAllDefinitions().OfType<MyCubeBlockDefinition>()
                         .OrderBy(d => d.Id.TypeId.ToString(), StringComparer.Ordinal).ThenBy(d => d.Id.SubtypeName, StringComparer.Ordinal).ToList())
            {
                string key = def.Id.TypeId.ToString().Replace("MyObjectBuilder_", "") + "/" + def.Id.SubtypeName;
                string live = "";
                try
                {
                    var grid = GridScene.Single(def);
                    var block = grid.CubeBlocks.First();
                    live = "\"seals\": {" + string.Join(", ", Seals(block)) + "}, \"upgrades\": [" + string.Join(", ", Upgrades(block)) + "], ";
                    string kind = def.SymmetryX + "," + def.SymmetryY + "," + def.SymmetryZ;
                    if (!mirrors.ContainsKey(kind))
                        mirrors[kind] = Mirror(def, grid);
                    live += "\"mirror\": " + Str(kind) + ", ";
                    GridScene.Close(grid);
                }
                catch (Exception e)
                {
                    failed++;
                    while (e.InnerException != null)
                        e = e.InnerException;
                    Console.Error.WriteLine("{0}: {1} {2}", key, e.GetType().Name, (e.StackTrace ?? "").Split('\n')[0].Trim());
                }
                rows.Add(Str(key) + ": {" + live + "\"mount\": {" + string.Join(", ", Mount(def)) + "}, \"components\": ["
                    + string.Join(", ", (def.Components ?? new MyCubeBlockDefinition.Component[0]).Select(c => "[" + Str(c.Definition.Id.SubtypeName) + ", " + c.Count + "]"))
                    + "], \"mirror_block\": " + (string.IsNullOrEmpty(def.MirroringBlock) ? "null" : Str(def.MirroringBlock))
                    + ", \"name\": " + Str(def.DisplayNameText ?? "") + "}");
            }
            File.WriteAllText(outPath, "{\"blocks\": {\n" + string.Join(",\n", rows) + "\n}, \"mirrors\": {\n"
                + string.Join(",\n", mirrors.Select(m => Str(m.Key) + ": " + m.Value)) + "\n}}\n");
            Console.WriteLine("wrote {0} blocks ({1} without live answers), {2} symmetry kinds to {3}", rows.Count, failed, mirrors.Count, outPath);
            return failed == 0 ? 0 : 3;
        }

        static IEnumerable<string> Seals(MySlimBlock block)
        {
            for (var it = new Vector3I_RangeIterator(ref block.Min, ref block.Max); it.IsValid(); it.MoveNext())
            {
                var cell = it.Current;
                var held = Base6Directions.EnumDirections
                    .Where(d => MyGridGasSystem.IsAirtightBlock(block, cell, Base6Directions.GetVector(d))).Select(d => Str(d.ToString())).ToList();
                if (held.Count > 0)
                {
                    var c = cell - block.Min;
                    yield return Str(c.X + "," + c.Y + "," + c.Z) + ": [" + string.Join(", ", held) + "]";
                }
            }
        }

        static IEnumerable<string> Upgrades(MySlimBlock block)
        {
            if (block.FatBlock == null || string.IsNullOrEmpty(block.BlockDefinition.Model))
                return new string[0];
            return MyMultilineConveyorEndpoint.GetLinePositions(block.FatBlock, "detector_upgrade").Select(p =>
            {
                var c = p.LocalGridPosition + block.BlockDefinition.Center;
                return "{\"cell\": [" + c.X + ", " + c.Y + ", " + c.Z + "], \"dir\": " + Str(p.Direction.ToString()) + "}";
            }).ToList();
        }

        /// <summary>The share of each face the definition's mount points cover (they stand 0.001 inside a cell's edge).</summary>
        static IEnumerable<string> Mount(MyCubeBlockDefinition def)
        {
            var area = new Dictionary<Base6Directions.Direction, float>();
            foreach (var m in def.MountPoints ?? new MyCubeBlockDefinition.MountPoint[0])
            {
                var span = Vector3.Abs(m.End - m.Start) + new Vector3(0.002f);
                var size = new Vector3(def.Size);
                var n = Vector3I.Abs(m.Normal);
                float a = n.X == 1 ? span.Y * span.Z / (size.Y * size.Z) : n.Y == 1 ? span.X * span.Z / (size.X * size.Z) : span.X * span.Y / (size.X * size.Y);
                var d = Base6Directions.GetDirection(m.Normal);
                area[d] = (area.TryGetValue(d, out var had) ? had : 0) + a;
            }
            return area.OrderBy(x => x.Key).Select(x => Str(x.Key.ToString()) + ": " + Math.Round(Math.Min(x.Value, 1f), 3).ToString("R", C));
        }

        static string Mirror(MyCubeBlockDefinition def, MyCubeGrid grid)
        {
            var gizmo = new MyCubeBuilderGizmo();
            var spaces = (Array)typeof(MyCubeBuilderGizmo).GetField("m_spaces", Any).GetValue(gizmo);
            object from = spaces.GetValue(0), to = spaces.GetValue(1);
            var t = from.GetType();
            var matrix = t.GetField("m_localMatrixAdd", Any);
            t.GetField("m_blockDefinition", Any).SetValue(from, def);
            var mirror = typeof(MyCubeBuilderGizmo).GetMethod("MirrorGizmoSpace", Any);
            var planes = new List<string>();
            foreach (var (name, plane) in new[] { ("X", MySymmetrySettingModeEnum.XPlane), ("Y", MySymmetrySettingModeEnum.YPlane), ("Z", MySymmetrySettingModeEnum.ZPlane) })
            {
                var poses = new List<string>();
                foreach (var f in Base6Directions.EnumDirections)
                    foreach (var u in Base6Directions.EnumDirections)
                    {
                        if (Base6Directions.GetAxis(f) == Base6Directions.GetAxis(u))
                            continue;
                        new MyBlockOrientation(f, u).GetMatrix(out Matrix m);
                        matrix.SetValue(from, m);
                        mirror.Invoke(gizmo, new object[] { to, from, plane, Vector3I.Zero, false, def, grid });
                        var r = (Matrix)matrix.GetValue(to);
                        poses.Add(Str(f + "," + u) + ": " + Str(Base6Directions.GetClosestDirection(r.Forward) + "," + Base6Directions.GetClosestDirection(r.Up)));
                    }
                planes.Add(Str(name) + ": {" + string.Join(", ", poses) + "}");
            }
            return "{" + string.Join(", ", planes) + "}";
        }

        static string Str(string s)
        {
            var o = new StringBuilder("\"");
            foreach (char c in s)
                o.Append(c == '"' || c == '\\' ? "\\" + c : c < ' ' ? "\\u" + ((int)c).ToString("x4") : c.ToString());
            return o.Append('"').ToString();
        }
    }
}
