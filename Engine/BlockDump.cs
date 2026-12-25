using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems.Conveyors;
using VRage.Game;
using VRage.Game.Models;
using VRage.Utils;
using VRageMath;
using VRageRender.Import;

namespace SEOffline
{
    /// <summary>
    /// dump-blocks-ext: everything a ship-building script needs about each cube block, as JSON
    /// keyed "TypeId/Subtype":
    ///   size, center (the cell a block's Position refers to), cube_size, mass, model,
    ///   conveyor_ports - [{cell:[x,y,z] relative to center, dir, small, name}], answered by
    ///                    MyMultilineConveyorEndpoint.GetLinePositions for the model's
    ///                    "detector_conveyor" dummies (models are read for their dummies only),
    ///   dummies        - every dummy name and position (mechanical attach points etc.),
    ///   stats          - every simple public field declared below MyCubeBlockDefinition
    ///                    (thrust, gas capacity, power output, piston/rotor limits...).
    ///
    /// dump-meshes: triangle meshes of chosen blocks (model space, metres), for a blueprint viewer.
    /// </summary>
    public static class BlockDump
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        public static int Run(string outPath, string filter)
        {
            var sb = new StringBuilder("{\n");
            int n = 0, failedModels = 0;
            foreach (var def in AllBlocks())
            {
                string key = Key(def);
                if (filter != null && key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (n++ > 0)
                    sb.Append(",\n");
                sb.Append(Str(key)).Append(": {");
                sb.Append("\"cube_size\": ").Append(Str(def.CubeSize.ToString()));
                sb.Append(", \"size\": ").Append(V(def.Size));
                sb.Append(", \"center\": ").Append(V(def.Center));
                sb.Append(", \"mass\": ").Append(F(def.Mass));
                sb.Append(", \"public\": ").Append(def.Public ? "true" : "false");
                sb.Append(", \"model\": ").Append(Str(def.Model ?? ""));
                sb.Append(", \"model_offset\": ").Append(V(def.ModelOffset));

                var ports = new List<string>();
                var dummies = new List<string>();
                try
                {
                    if (!string.IsNullOrEmpty(def.Model))
                    {
                        var model = MyModels.GetModelOnlyDummies(def.Model);
                        var bare = BareBlock.Of<MyCubeBlock>(def);
                        foreach (var kv in model.Dummies)
                        {
                            dummies.Add("{\"name\": " + Str(kv.Key) + ", \"pos\": " + V(kv.Value.Matrix.Translation) + "}");
                            // one dummy at a time, so each port keeps its dummy's name
                            var alone = new Dictionary<string, MyModelDummy> { { kv.Key, kv.Value } };
                            foreach (var port in MyMultilineConveyorEndpoint.GetLinePositions(bare, alone, "detector_conveyor"))
                                ports.Add("{\"cell\": " + V(port.LocalGridPosition) + ", \"dir\": " + Str(port.Direction.ToString())
                                    + ", \"small\": " + (kv.Key.ToLowerInvariant().Contains("small") ? "true" : "false")
                                    + ", \"name\": " + Str(kv.Key) + "}");
                        }
                    }
                }
                catch (Exception e)
                {
                    failedModels++;
                    dummies.Add("{\"error\": " + Str(e.GetType().Name + ": " + e.Message) + "}");
                }
                sb.Append(", \"mod\": ").Append(def.Context == null || def.Context.IsBaseGame ? "null" : Str(def.Context.ModName ?? ""));
                sb.Append(", \"dlcs\": [").Append(string.Join(", ", (def.DLCs ?? new string[0]).Select(Str))).Append("]");
                sb.Append(", \"airtight\": ").Append(def.IsAirTight.HasValue ? (def.IsAirTight.Value ? "true" : "false") : "null");
                sb.Append(", \"pressurized\": {").Append(Pressurized(def)).Append("}");
                sb.Append(", \"conveyor_ports\": [").Append(string.Join(", ", ports)).Append("]");
                sb.Append(", \"dummies\": [").Append(string.Join(", ", dummies)).Append("]");
                sb.Append(", \"stats\": {").Append(Stats(def)).Append("}");
                sb.Append("}");
            }
            sb.Append("\n}\n");
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine("wrote {0} blocks to {1} ({2} models could not be read)", n, outPath, failedModels);
            return 0;
        }

        /// <summary>Writes {"Type/Subtype": {"model_offset":[..], "tris": [[x,y,z, x,y,z, x,y,z], ...]}}
        /// for every block whose key contains one of the filters (or all blocks if none).</summary>
        public static int Meshes(string outPath, IList<string> filters)
        {
            var sb = new StringBuilder("{\n");
            int n = 0, failed = 0;
            foreach (var def in AllBlocks())
            {
                string key = Key(def);
                if (filters.Count > 0 && !filters.Any(f => key.Equals(f, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (string.IsNullOrEmpty(def.Model) && def.CubeDefinition == null)
                    continue;
                try
                {
                    var tris = new List<string>();
                    string source;
                    if (def.CubeDefinition != null)
                    {
                        // Armour: the game assembles it from per-face side models (topology tiles).
                        var models = new List<string>();
                        var matrices = new List<MatrixD>();
                        float cube = MyDefinitionManager.Static.GetCubeSize(def.CubeSize);
                        Sandbox.Game.Entities.MyCubeGrid.GetCubeParts(def, Vector3I.Zero, Matrix.Identity, cube, models, matrices,
                            new List<Vector3>(), new List<Vector4UByte>(), false);
                        for (int p = 0; p < models.Count; p++)
                            AddTriangles(tris, MyModels.GetModelOnlyData(models[p]), matrices[p]);
                        source = "armor:" + def.CubeDefinition.CubeTopology;
                    }
                    else
                    {
                        // Everything else: the lowest-detail LOD, which keeps renders fast.
                        var model = MyModels.GetModelOnlyData(def.Model);
                        source = def.Model;
                        var lods = model.LODs;
                        if (lods != null && lods.Length > 0 && !string.IsNullOrEmpty(lods[lods.Length - 1].Model))
                        {
                            string lodPath = lods[lods.Length - 1].Model;
                            if (!lodPath.EndsWith(".mwm", StringComparison.OrdinalIgnoreCase))
                                lodPath += ".mwm";
                            try
                            {
                                var lod = MyModels.GetModelOnlyData(lodPath);
                                if (lod != null && lod.GetTrianglesCount() > 0)
                                {
                                    model = lod;
                                    source = lodPath;
                                }
                            }
                            catch
                            {
                            }
                        }
                        AddTriangles(tris, model, MatrixD.Identity);
                    }
                    if (n++ > 0)
                        sb.Append(",\n");
                    sb.Append(Str(key)).Append(": {\"model_offset\": ").Append(V(def.ModelOffset))
                      .Append(", \"source\": ").Append(Str(source))
                      .Append(", \"tris\": [").Append(string.Join(",", tris)).Append("]}");
                }
                catch (Exception e)
                {
                    failed++;
                    Console.Error.WriteLine("mesh failed for " + key + ": " + e.GetType().Name + ": " + e.Message);
                }
            }
            sb.Append("\n}\n");
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine("wrote {0} meshes to {1} ({2} failed)", n, outPath, failed);
            return failed == 0 ? 0 : 1;
        }

        static void AddTriangles(List<string> tris, MyModel model, MatrixD transform)
        {
            int triCount = model.GetTrianglesCount();
            for (int i = 0; i < triCount; i++)
            {
                var tri = model.GetTriangle(i);
                var a = Vector3D.Transform(model.GetVertex(tri.I0), transform);
                var b = Vector3D.Transform(model.GetVertex(tri.I1), transform);
                var c = Vector3D.Transform(model.GetVertex(tri.I2), transform);
                tris.Add("[" + D(a.X) + "," + D(a.Y) + "," + D(a.Z) + "," + D(b.X) + "," + D(b.Y) + "," + D(b.Z) + "," + D(c.X) + "," + D(c.Y) + "," + D(c.Z) + "]");
            }
        }

        /// <summary>The definition's per-cell face pressurization (MyCubeBlockDefinition.InitPressurization),
        /// as {"x,y,z": {"always": [dirs], "closed": [dirs]}} in block-local cells; faces not listed leak.</summary>
        static string Pressurized(MyCubeBlockDefinition def)
        {
            if (def.IsCubePressurized == null)
                return "";
            var cells = new List<string>();
            foreach (var cell in def.IsCubePressurized)
            {
                var always = new List<string>();
                var closed = new List<string>();
                foreach (var face in cell.Value)
                {
                    string dir = Str(Base6Directions.GetDirection(face.Key).ToString());
                    if (face.Value == MyCubeBlockDefinition.MyCubePressurizationMark.PressurizedAlways)
                        always.Add(dir);
                    else if (face.Value == MyCubeBlockDefinition.MyCubePressurizationMark.PressurizedClosed)
                        closed.Add(dir);
                }
                if (always.Count + closed.Count > 0)
                    cells.Add(Str(cell.Key.X + "," + cell.Key.Y + "," + cell.Key.Z) + ": {\"always\": [" + string.Join(", ", always)
                        + "], \"closed\": [" + string.Join(", ", closed) + "]}");
            }
            return string.Join(", ", cells);
        }

        static string D(double d) => Math.Round(d, 4).ToString("R", C);

        static IEnumerable<MyCubeBlockDefinition> AllBlocks() =>
            MyDefinitionManager.Static.GetAllDefinitions().OfType<MyCubeBlockDefinition>()
                .OrderBy(d => d.Id.TypeId.ToString()).ThenBy(d => d.Id.SubtypeName);

        static string Key(MyCubeBlockDefinition def) =>
            def.Id.TypeId.ToString().Replace("MyObjectBuilder_", "") + "/" + def.Id.SubtypeName;

        static string Stats(MyCubeBlockDefinition def)
        {
            var parts = new List<string>();
            for (var t = def.GetType(); t != null && t != typeof(MyCubeBlockDefinition); t = t.BaseType)
            {
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    object v;
                    try { v = f.GetValue(def); }
                    catch { continue; }
                    string s = Value(v);
                    if (s != null)
                        parts.Add(Str(f.Name) + ": " + s);
                }
            }
            return string.Join(", ", parts);
        }

        static string Value(object v)
        {
            switch (v)
            {
                case null: return null;
                case float f: return float.IsNaN(f) || float.IsInfinity(f) ? null : F(f);
                case double d: return double.IsNaN(d) || double.IsInfinity(d) ? null : d.ToString("R", C);
                case int i: return i.ToString(C);
                case long l: return l.ToString(C);
                case bool b: return b ? "true" : "false";
                case string s: return Str(s);
                case Enum e: return Str(e.ToString());
                case Vector3 v3: return V(v3);
                case Vector3I v3i: return V(v3i);
                case MyDefinitionId id: return Str(id.ToString());
                case MyStringHash h: return Str(h.String);
                default: return null;
            }
        }

        static string F(float f) => f.ToString("R", C);
        static string V(Vector3 v) => "[" + F(v.X) + ", " + F(v.Y) + ", " + F(v.Z) + "]";
        static string V(Vector3I v) => "[" + v.X + ", " + v.Y + ", " + v.Z + "]";
        static string Str(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
