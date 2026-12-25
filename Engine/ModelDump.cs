using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Sandbox.Definitions;
using VRage.Game.Entity;
using VRage.Game.Models;
using VRageMath;
using VRageRender.Models;

namespace SEOffline
{
    /// <summary>
    /// dump-models OUTDIR [--lod N] [--mod DIR|ID]... [--mod-only] [Type/Subtype ...]: complete block models for a
    /// viewer, with materials. Mods load as the game loads them (their definitions' model paths point into the mod's
    /// folder: MyDefinitionManager.ProcessContentFilePath); --mod-only keeps the blocks a mod defines or redefines.
    ///   models.bin   float32 per vertex: position (3), normal (3), uv (2); three vertices a triangle, in
    ///                block model space (metres), subparts placed in their default pose
    ///   models.json  {"materials": [{name, technique, textures{slot: path}}],
    ///                 "failed": [{key, error}],
    ///                 "blocks": {"Type/Subtype": {model_offset, source, lod, content and mod (a mod block's: its
    ///                            models' textures resolve in content first, then in the game's Content, as the
    ///                            renderer does),
    ///                            parts: [{m: material index, first: vertex, count: vertices, sub: subpart path}],
    ///                            subparts: [{path, file, matrix (16, row-major, in the parent's space)}]}}}
    /// LOD 0 is the full model; N picks the model's Nth LOD where it has one, else its last.
    /// Subparts follow the game: a "subpart_" dummy with a "file" attribute loads that model beside its parent at
    /// Matrix.Normalize(dummy.Matrix) (MyEntitySubpart.GetSubpartFromDummy), and subparts nest. Aimed blocks (turrets,
    /// laser antennas, searchlights) then set their first two levels themselves: base1 to RotationY(azimuth), base2
    /// to RotationX(elevation), each keeping only its dummy's translation (MyLargeTurretBase.RotateModels and its
    /// twins in MyLaserAntenna and MySearchlight). At rest both angles are 0, so those levels drop the dummy's
    /// rotation; "matrix" records the matrix used.
    /// A filter "Model/PATH" dumps that model file on its own (any .mwm, keyed as the armour tiles are).
    /// --items adds the models that are not blocks: physical items as "Item/Type/Subtype" (their floating and in-hand
    /// model) and missile ammo as "Ammo/Subtype" (MissileModelName, the projectile in flight). Filters match them too.
    /// </summary>
    public static class ModelDump
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        const int MaxDepth = 6;
        const int BytesPerVertex = 8 * sizeof(float);

        public static int Run(string outDir, int lod, IList<string> filters, bool modOnly = false, bool items = false)
        {
            var failures = new List<string>();
            Directory.CreateDirectory(outDir);
            var materials = new List<string>();
            var materialIndex = new Dictionary<string, int>();
            var blocks = new List<string>();
            int n = 0, failed = 0;
            long vertices = 0;
            using (var bin = new BinaryWriter(File.Create(Path.Combine(outDir, "models.bin"))))
            {
                foreach (var def in MyDefinitionManager.Static.GetAllDefinitions().OfType<MyCubeBlockDefinition>()
                             .OrderBy(d => d.Id.TypeId.ToString()).ThenBy(d => d.Id.SubtypeName))
                {
                    string key = def.Id.TypeId.ToString().Replace("MyObjectBuilder_", "") + "/" + def.Id.SubtypeName;
                    if (filters.Count > 0 && !filters.Any(f => key.Equals(f, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (string.IsNullOrEmpty(def.Model) && def.CubeDefinition == null)
                        continue;
                    bool fromMod = def.Context != null && !def.Context.IsBaseGame;
                    if (modOnly && !fromMod)
                        continue;
                    try
                    {
                        var parts = new List<string>();
                        var subparts = new List<string>();
                        string source;
                        var w = new Writer(bin, vertices, materials, materialIndex, parts);
                        if (def.CubeDefinition != null)
                        {
                            // Armour: the game assembles it from per-face side models (topology tiles).
                            var models = new List<string>();
                            var matrices = new List<MatrixD>();
                            float cube = MyDefinitionManager.Static.GetCubeSize(def.CubeSize);
                            Sandbox.Game.Entities.MyCubeGrid.GetCubeParts(def, Vector3I.Zero, Matrix.Identity, cube, models,
                                matrices, new List<Vector3>(), new List<Vector4UByte>(), false);
                            for (int p = 0; p < models.Count; p++)
                                w.Add(MyModels.GetModelOnlyData(models[p]), (Matrix)matrices[p], "");
                            source = "armor:" + def.CubeDefinition.CubeTopology;
                        }
                        else
                        {
                            source = Lod(def.Model, lod);
                            bool aimed = def is MyLargeTurretBaseDefinition || def is MyLaserAntennaDefinition
                                         || def is MySearchlightDefinition;
                            AddWithSubparts(w, def.Model, lod, Matrix.Identity, "", subparts, 0, (sub, e) => failures.Add(Failure(key + " subpart " + sub, e)), aimed);
                        }
                        vertices = w.Vertices;
                        if (n++ > 0)
                            blocks.Add(",\n");
                        blocks.Add(Str(key) + ": {\"model_offset\": " + V(def.ModelOffset) + ", \"source\": " + Str(source)
                            + ", \"lod\": " + lod + (fromMod ? ", \"content\": " + Str(def.Context.ModPath ?? "")
                                                               + ", \"mod\": " + Str(def.Context.ModName ?? "") : "")
                            + ", \"parts\": [" + string.Join(", ", parts) + "], \"subparts\": ["
                            + string.Join(", ", subparts) + "]}");
                    }
                    catch (Exception e)
                    {
                        Rewind(bin, vertices);
                        failed++;
                        failures.Add(Failure(key, e));
                        Console.Error.WriteLine("model failed for " + key + ": " + e.GetType().Name + ": " + e.Message);
                    }
                }
                // Armour as the game draws it: each face tile, and each edge (bezel) model, on its own, keyed
                // "Model/<path>" (dump-armor says which tiles and edges a block has where).
                var extra = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                if (filters.Count == 0 && !modOnly)
                {
                    foreach (var def in MyDefinitionManager.Static.GetAllDefinitions().OfType<MyCubeBlockDefinition>()
                                 .Where(d => d.CubeDefinition?.Model != null))
                        foreach (var m in def.CubeDefinition.Model)
                            if (!string.IsNullOrEmpty(m))
                                extra.Add(m);
                    // construction stages: what a part-built block shows
                    foreach (var def in MyDefinitionManager.Static.GetAllDefinitions().OfType<MyCubeBlockDefinition>()
                                 .Where(d => d.BuildProgressModels != null))
                        foreach (var m in def.BuildProgressModels)
                            if (!string.IsNullOrEmpty(m.File))
                                extra.Add(m.File);
                    foreach (var ed in MyDefinitionManager.Static.GetAllDefinitions().OfType<MyEdgesDefinition>())
                        foreach (var s in new[] { ed.Small, ed.Large })
                            if (s != null)
                                foreach (var m in new[] { s.Horisontal, s.HorisontalDiagonal, s.Vertical, s.VerticalDiagonal })
                                    if (!string.IsNullOrEmpty(m))
                                        extra.Add(m);
                }
                // a "Model/<path>" filter dumps that model file alone, block or not (a viewer's parts on bones)
                foreach (var f in filters)
                    if (f.StartsWith("Model/", StringComparison.OrdinalIgnoreCase) && f.Length > 6)
                        extra.Add(f.Substring(6));
                foreach (var model in extra)
                {
                    try
                    {
                        var parts = new List<string>();
                        var w = new Writer(bin, vertices, materials, materialIndex, parts);
                        w.Add(MyModels.GetModelOnlyData(Lod(model, lod)), Matrix.Identity, "");
                        vertices = w.Vertices;
                        if (n++ > 0)
                            blocks.Add(",\n");
                        blocks.Add(Str("Model/" + model) + ": {\"model_offset\": [0, 0, 0], \"source\": " + Str(Lod(model, lod))
                            + ", \"lod\": " + lod + ", \"parts\": [" + string.Join(", ", parts) + "], \"subparts\": []}");
                    }
                    catch (Exception e)
                    {
                        Rewind(bin, vertices);
                        failed++;
                        failures.Add(Failure("Model/" + model, e));
                        Console.Error.WriteLine("model failed for " + model + ": " + e.GetType().Name + ": " + e.Message);
                    }
                }
                if (items)
                {
                    // Models that are not blocks: what an item looks like floating or in hand (ammo boxes,
                    // components, tools) and what a missile or torpedo looks like in flight.
                    var other = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var def in MyDefinitionManager.Static.GetAllDefinitions().OfType<MyPhysicalItemDefinition>())
                        if (!string.IsNullOrEmpty(def.Model))
                            other["Item/" + def.Id.TypeId.ToString().Replace("MyObjectBuilder_", "") + "/"
                                  + def.Id.SubtypeName] = def.Model;
                    // ammo is not in GetAllDefinitions: reach it through its magazines, as the weapons do
                    foreach (var mag in MyDefinitionManager.Static.GetAllDefinitions().OfType<MyAmmoMagazineDefinition>())
                    {
                        MyAmmoDefinition ammo = null;
                        try
                        {
                            ammo = MyDefinitionManager.Static.GetAmmoDefinition(mag.AmmoDefinitionId);
                        }
                        catch (Exception)
                        {
                        }
                        if (ammo is MyMissileAmmoDefinition m && !string.IsNullOrEmpty(m.MissileModelName))
                            other["Ammo/" + m.Id.SubtypeName] = m.MissileModelName;
                    }
                    foreach (var kv in other)
                    {
                        if (filters.Count > 0 && !filters.Any(f => kv.Key.Equals(f, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        try
                        {
                            var parts = new List<string>();
                            var w = new Writer(bin, vertices, materials, materialIndex, parts);
                            w.Add(MyModels.GetModelOnlyData(Lod(kv.Value, lod)), Matrix.Identity, "");
                            vertices = w.Vertices;
                            if (n++ > 0)
                                blocks.Add(",\n");
                            blocks.Add(Str(kv.Key) + ": {\"model_offset\": [0, 0, 0], \"source\": " + Str(Lod(kv.Value, lod))
                                + ", \"lod\": " + lod + ", \"parts\": [" + string.Join(", ", parts) + "], \"subparts\": []}");
                        }
                        catch (Exception e)
                        {
                            Rewind(bin, vertices);
                            failed++;
                            failures.Add(Failure(kv.Key, e));
                            Console.Error.WriteLine("model failed for " + kv.Key + ": " + e.GetType().Name + ": " + e.Message);
                        }
                    }
                }
            }
            var sb = new StringBuilder("{\"failed\": [" + string.Join(", ", failures) + "],\n\"materials\": [\n");
            sb.Append(string.Join(",\n", materials));
            sb.Append("\n], \"blocks\": {\n");
            foreach (var b in blocks)
                sb.Append(b);
            sb.Append("\n}}\n");
            File.WriteAllText(Path.Combine(outDir, "models.json"), sb.ToString());
            Console.WriteLine("wrote {0} block models, {1} vertices, {2} materials to {3} ({4} failed)", n, vertices,
                materials.Count, outDir, failed);
            // a model that fails (an old mod's missing file) is listed and the rest are kept: fail only with none written
            return n > 0 || failed == 0 ? 0 : 1;
        }

        static string Failure(string key, Exception e) => "{\"key\": " + Str(key) + ", \"error\": " + Str(e.GetType().Name + ": " + e.Message) + "}";

        /// <summary>Drops what a failed model wrote: the next one starts at this vertex.</summary>
        static void Rewind(BinaryWriter bin, long vertices)
        {
            bin.Flush();
            bin.BaseStream.SetLength(vertices * BytesPerVertex);
            bin.BaseStream.Position = vertices * BytesPerVertex;
        }

        /// <summary>The model file for a LOD: 0 the model itself, else its Nth LOD or its last.</summary>
        static string Lod(string model, int lod)
        {
            if (lod <= 0)
                return model;
            var lods = MyModels.GetModelOnlyData(model).LODs;
            if (lods == null || lods.Length == 0)
                return model;
            string path = lods[Math.Min(lod, lods.Length) - 1].Model;
            if (string.IsNullOrEmpty(path))
                return model;
            if (!path.EndsWith(".mwm", StringComparison.OrdinalIgnoreCase))
                path += ".mwm";
            try
            {
                var m = MyModels.GetModelOnlyData(path);
                return m != null && m.GetTrianglesCount() > 0 ? path : model;
            }
            catch
            {
                return model;
            }
        }

        static void AddWithSubparts(Writer w, string model, int lod, Matrix transform, string path, List<string> subparts,
            int depth, Action<string, Exception> lost, bool aimed = false)
        {
            w.Add(MyModels.GetModelOnlyData(Lod(model, lod)), transform, path);
            if (depth >= MaxDepth)
                return;
            // Subpart dummies live on the full model; its LODs may not carry them.
            var dummies = MyModels.GetModelOnlyDummies(model).Dummies;
            if (dummies == null)
                return;
            foreach (var kv in dummies)
            {
                var data = new MyEntitySubpart.Data();
                if (!MyEntitySubpart.GetSubpartFromDummy(model, kv.Key, kv.Value, ref data))
                    continue;
                string sub = path.Length == 0 ? data.Name : path + "/" + data.Name;
                if (aimed && depth < 2)                                  // base1, base2: the block aims them
                    data.InitialTransform = Matrix.CreateTranslation(data.InitialTransform.Translation);
                subparts.Add("{\"path\": " + Str(sub) + ", \"file\": " + Str(data.File) + ", \"matrix\": " + M(data.InitialTransform) + "}");
                try
                {
                    AddWithSubparts(w, data.File, lod, data.InitialTransform * transform, sub, subparts, depth + 1, lost, aimed);
                }
                catch (Exception e)
                {
                    lost(sub, e);
                    Console.Error.WriteLine("subpart " + sub + " of " + model + " failed: " + e.GetType().Name + ": " + e.Message);
                }
            }
        }

        /// <summary>Writes a model's triangles, grouped by mesh part (material).</summary>
        class Writer
        {
            readonly BinaryWriter bin;
            readonly List<string> materials, parts;
            readonly Dictionary<string, int> materialIndex;
            public long Vertices;
            float patternScale = 1f;

            public Writer(BinaryWriter bin, long vertices, List<string> materials, Dictionary<string, int> materialIndex,
                List<string> parts)
            {
                this.bin = bin;
                Vertices = vertices;
                this.materials = materials;
                this.materialIndex = materialIndex;
                this.parts = parts;
            }

            public void Add(MyModel model, Matrix transform, string sub)
            {
                if (model == null)
                    return;
                bool uv = model.LoadTexCoordData() && model.TexCoords != null;
                // the renderer divides a model's UVs by its PatternScale as it loads the mesh (MyMeshes): an armour
                // tile then spans one cell of its pattern atlas, which the grid's pattern offset picks
                patternScale = model.PatternScale > 0 ? model.PatternScale : 1f;
                var meshes = model.GetMeshList();
                foreach (var mesh in meshes)
                {
                    if (mesh.TriCount <= 0)
                        continue;
                    long first = Vertices;
                    for (int i = mesh.TriStart; i < mesh.TriStart + mesh.TriCount; i++)
                    {
                        var tri = model.GetTriangle(i);
                        Vertex(model, tri.I0, transform, uv);
                        Vertex(model, tri.I1, transform, uv);
                        Vertex(model, tri.I2, transform, uv);
                    }
                    parts.Add("{\"m\": " + Material(mesh.Material) + ", \"first\": " + first + ", \"count\": "
                        + (Vertices - first) + ", \"sub\": " + Str(sub) + "}");
                }
            }

            void Vertex(MyModel model, int i, Matrix transform, bool uv)
            {
                var p = Vector3.Transform(model.GetVertex(i), transform);
                var nrm = Vector3.Normalize(Vector3.TransformNormal(model.GetVertexNormal(i), transform));
                bin.Write(p.X); bin.Write(p.Y); bin.Write(p.Z);
                bin.Write(nrm.X); bin.Write(nrm.Y); bin.Write(nrm.Z);
                if (uv && i < model.TexCoords.Length)
                {
                    var t = model.TexCoords[i].ToVector2() / patternScale;
                    bin.Write(t.X); bin.Write(t.Y);
                }
                else
                {
                    bin.Write(0f); bin.Write(0f);
                }
                Vertices++;
            }

            int Material(MyMeshMaterial m)
            {
                var textures = m.Textures == null ? "" : string.Join(", ",
                    m.Textures.OrderBy(t => t.Key).Select(t => Str(t.Key) + ": " + Str(t.Value ?? "")));
                string json = "{\"name\": " + Str(m.Name ?? "") + ", \"technique\": " + Str(m.DrawTechnique.ToString())
                    + ", \"textures\": {" + textures + "}}";
                if (!materialIndex.TryGetValue(json, out int idx))
                {
                    idx = materials.Count;
                    materials.Add(json);
                    materialIndex[json] = idx;
                }
                return idx;
            }
        }

        static string F(float f) => f.ToString("R", C);
        static string V(Vector3 v) => "[" + F(v.X) + ", " + F(v.Y) + ", " + F(v.Z) + "]";
        static string M(Matrix m) => "[" + string.Join(", ", new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }.Select(F)) + "]";
        static string Str(string s) => JsonText.Str(s);
    }
}
