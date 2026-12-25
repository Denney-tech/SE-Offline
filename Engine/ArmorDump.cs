using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Sandbox.Definitions;
using VRage.Game;
using VRage.Game.Models;
using VRage.Utils;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    /// dump-armor OUT.json: what a viewer needs to draw armour as the game does, with every table already worked
    /// through the game's own code (MyCubeGrid.GetCubeParts, AddBlockEdges, MyCubeGridDefinitions):
    ///   blocks.KEY.orient["Fwd,Up"] = {tiles: [{model, matrix (16, row-major, metres, about the cell's centre),
    ///          n (the normal the pattern offset is chosen by), pattern [x, y] (scaled), scale_tile [x, y],
    ///          shift [x,y,z] (Slope2Base's untagged tiles take their pattern from the next cell)}],
    ///          edges: [{p0, p1 (half cells, about the centre), n0, n1}]}
    ///   blocks.KEY: topology, show_edges, edge_type (the edges definition), cube_size
    ///   edge_orientations["x,y,z"] = {type, forward, up}: per edge direction, its model kind and orientation
    ///   edge_types: MyCubeEdgeType names by value; edges[name] = {small|large: {Horizontal, ...: model}}
    ///   samples: [{key, orient, pos, offsets [[x, y, w, h], ...]}] from GetCubeParts itself, to check a port of the
    ///            pattern offset against
    /// </summary>
    public static class ArmorDump
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        public static int Run(string outPath)
        {
            var rnd = new Random(1234);
            var sb = new StringBuilder("{\"blocks\": {\n");
            var samples = new List<string>();
            var edgeTypes = new HashSet<string>();
            int n = 0;
            var dirs = (Base6Directions.Direction[])Enum.GetValues(typeof(Base6Directions.Direction));
            foreach (var def in MyDefinitionManager.Static.GetAllDefinitions().OfType<MyCubeBlockDefinition>()
                         .Where(d => d.CubeDefinition != null)
                         .OrderBy(d => d.Id.TypeId.ToString()).ThenBy(d => d.Id.SubtypeName))
            {
                string key = def.Id.TypeId.ToString().Replace("MyObjectBuilder_", "") + "/" + def.Id.SubtypeName;
                float cube = MyDefinitionManager.Static.GetCubeSize(def.CubeSize);
                var cd = def.CubeDefinition;
                var info = MyCubeGridDefinitions.GetTopologyInfo(cd.CubeTopology);
                bool showEdges = def.BlockTopology == MyBlockTopology.Cube && cd.ShowEdges;
                if (showEdges && def.EdgeType != null)
                    edgeTypes.Add(def.EdgeType);
                var orients = new List<string>();
                foreach (var f in dirs)
                    foreach (var u in dirs)
                    {
                        if (Base6Directions.GetAxis(f) == Base6Directions.GetAxis(u))
                            continue;
                        var o = new MyBlockOrientation(f, u);
                        o.GetMatrix(out Matrix rot);
                        orients.Add(Str(f + "," + u) + ": {\"tiles\": [" + string.Join(", ", Tiles(def, o, cube)) +
                            "], \"edges\": [" + (showEdges ? string.Join(", ", Edges(info, o)) : "") + "]}");
                        if (rnd.NextDouble() < 0.2)
                        {
                            var pos = new Vector3I(rnd.Next(-60, 60), rnd.Next(-60, 60), rnd.Next(-60, 60));
                            var models = new List<string>();
                            var mats = new List<MatrixD>();
                            var offs = new List<Vector4UByte>();
                            Sandbox.Game.Entities.MyCubeGrid.GetCubeParts(def, pos, rot, cube, models, mats, new List<Vector3>(),
                                offs, true);
                            samples.Add("{\"key\": " + Str(key) + ", \"orient\": " + Str(f + "," + u) + ", \"pos\": " + V(pos)
                                + ", \"offsets\": [" + string.Join(", ", offs.Select(x => "[" + x.X + ", " + x.Y + ", " + x.Z + ", " + x.W + "]")) + "]}");
                        }
                    }
                if (n++ > 0)
                    sb.Append(",\n");
                sb.Append(Str(key)).Append(": {\"topology\": ").Append(Str(cd.CubeTopology.ToString()))
                  .Append(", \"show_edges\": ").Append(showEdges ? "true" : "false")
                  .Append(", \"edge_type\": ").Append(Str(def.EdgeType ?? ""))
                  .Append(", \"cube_size\": ").Append(Str(def.CubeSize.ToString()))
                  .Append(", \"size\": ").Append(V(def.Size))
                  .Append(", \"orient\": {").Append(string.Join(", ", orients)).Append("}}");
            }
            sb.Append("\n}, \"edge_orientations\": {");
            var eo = new List<string>();
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                    {
                        var d = new Vector3I(x, y, z);
                        if (d == Vector3I.Zero || !MyCubeGridDefinitions.EdgeOrientations.TryGetValue(d, out var e))
                            continue;
                        eo.Add(Str(x + "," + y + "," + z) + ": {\"type\": " + (int)e.EdgeType + ", \"forward\": " + V(e.Orientation.Forward)
                            + ", \"up\": " + V(e.Orientation.Up) + "}");
                    }
            sb.Append(string.Join(", ", eo)).Append("}, \"edge_types\": [");
            sb.Append(string.Join(", ", Enum.GetNames(typeof(MyCubeEdgeType)).Select(Str))).Append("], \"edges\": {");
            var defs = new List<string>();
            foreach (var name in edgeTypes.OrderBy(x => x))
            {
                var ed = MyDefinitionManager.Static.GetEdgesDefinition(new MyDefinitionId(typeof(MyObjectBuilder_EdgesDefinition), name));
                if (ed == null)
                    continue;
                defs.Add(Str(name) + ": {\"small\": " + Set(ed.Small) + ", \"large\": " + Set(ed.Large) + "}");
            }
            sb.Append(string.Join(", ", defs)).Append("}, \"build_models\": {");
            // construction stages (MySlimBlock.CalculateCurrentModel): the first whose upper bound covers the
            // block's build ratio; RandomOrientation turns it by AllPossible90rotations[|Position.GetHashCode()| % 24]
            var stages = new List<string>();
            foreach (var def in MyDefinitionManager.Static.GetAllDefinitions().OfType<MyCubeBlockDefinition>()
                         .Where(d => d.BuildProgressModels != null && d.BuildProgressModels.Length > 0)
                         .OrderBy(d => d.Id.TypeId.ToString()).ThenBy(d => d.Id.SubtypeName))
            {
                string key = def.Id.TypeId.ToString().Replace("MyObjectBuilder_", "") + "/" + def.Id.SubtypeName;
                stages.Add(Str(key) + ": [" + string.Join(", ", def.BuildProgressModels.Select(m =>
                    "{\"bound\": " + F(m.BuildRatioUpperBound) + ", \"file\": " + Str(m.File ?? "") + ", \"random\": "
                    + B(m.RandomOrientation) + "}")) + "]");
            }
            sb.Append(string.Join(",\n", stages)).Append("}, \"rotations\": [");
            sb.Append(string.Join(", ", MyCubeGridDefinitions.AllPossible90rotations.Select(m => Str(m.Forward + "," + m.Up))));
            sb.Append("], \"samples\": [\n");
            sb.Append(string.Join(",\n", samples)).Append("\n]}\n");
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine("wrote {0} armour blocks, {1} edge kinds, {2} samples to {3}", n, defs.Count, samples.Count, outPath);
            return 0;
        }

        /// <summary>GetCubeParts' tiles at the origin, and the normal and position shift its pattern offset uses.</summary>
        static IEnumerable<string> Tiles(MyCubeBlockDefinition def, MyBlockOrientation pose, float cube)
        {
            pose.GetMatrix(out Matrix rot);
            var models = new List<string>();
            var mats = new List<MatrixD>();
            var offs = new List<Vector4UByte>();
            Sandbox.Game.Entities.MyCubeGrid.GetCubeParts(def, Vector3I.Zero, rot, cube, models, mats, new List<Vector3>(), offs, true);
            // topologies that look alike turned share one orientation: the game's table says which its tiles are drawn in
            MyCubeGridDefinitions.GetTopologyUniqueOrientation(def.CubeDefinition.CubeTopology, pose).GetMatrix(out Matrix drawn);
            var tiles = MyCubeGridDefinitions.GetCubeTiles(def);
            for (int i = 0; i < models.Count; i++)
            {
                var t = tiles[i];
                var nrm = Vector3.TransformNormal(t.Normal, drawn);
                bool fromNext = def.CubeDefinition.CubeTopology == MyCubeTopology.Slope2Base && t.Id == MyStringId.NullOrEmpty;
                var shift = fromNext ? -Base6Directions.GetIntVector(Base6Directions.GetClosestDirection(nrm)) : Vector3I.Zero;
                var ps = def.CubeDefinition.PatternSize[i];
                int scale = (int)MyModels.GetModelOnlyData(models[i]).PatternScale;
                var st = def.CubeDefinition.ScaleTile[i];
                yield return "{\"model\": " + Str(models[i]) + ", \"matrix\": " + M((Matrix)mats[i]) + ", \"n\": " + V(nrm)
                    + ", \"pattern\": [" + ps.X * scale + ", " + ps.Y * scale + "], \"scale_tile\": [" + st.X + ", " + st.Y
                    + "], \"shift\": " + V(shift) + ", \"fixed\": " + (t.DontOffsetTexture ? "true" : "false")
                    // what UpdateParts hides faces between neighbours by: the tile in the block's own orientation
                    + ", \"cn\": " + V(Vector3.TransformNormal(t.Normal, rot)) + ", \"cu\": " + V(Vector3.TransformNormal(t.Up, rot))
                    + ", \"up\": " + V(t.Up) + ", \"full\": " + B(t.FullQuad) + ", \"round\": " + B(t.IsRounded)
                    + ", \"empty\": " + B(t.IsEmpty) + "}";
            }
        }

        /// <summary>AddBlockEdges' edges for a block at the origin in this orientation (half-cell units).</summary>
        static IEnumerable<string> Edges(MyCubeGridDefinitions.TableEntry info, MyBlockOrientation o)
        {
            string Turned(Vector3 v) => V(Vector3.TransformNormal(v, o));
            bool Known(int side) => side >= 0 && side < info.Tiles.Length;
            return info.Edges.Where(e => Known(e.Side0) && Known(e.Side1)).Select(e =>
                "{\"p0\": " + Turned(e.Point0) + ", \"p1\": " + Turned(e.Point1)
                + ", \"n0\": " + Turned(info.Tiles[e.Side0].Normal) + ", \"n1\": " + Turned(info.Tiles[e.Side1].Normal) + "}");
        }

        static string Set(MyEdgesModelSet s) => s == null ? "null" :
            "{\"Horizontal\": " + Str(s.Horisontal ?? "") + ", \"Horizontal_Diagonal\": " + Str(s.HorisontalDiagonal ?? "")
            + ", \"Vertical\": " + Str(s.Vertical ?? "") + ", \"Vertical_Diagonal\": " + Str(s.VerticalDiagonal ?? "") + "}";

        static string B(bool b) => b ? "true" : "false";
        static string F(float f) => f.ToString("R", C);
        static string V(Vector3 v) => "[" + F(v.X) + ", " + F(v.Y) + ", " + F(v.Z) + "]";
        static string V(Vector3I v) => "[" + v.X + ", " + v.Y + ", " + v.Z + "]";
        static string M(Matrix m) => "[" + string.Join(", ", new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }.Select(F)) + "]";
        static string Str(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
