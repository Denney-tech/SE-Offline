using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Sandbox.Definitions;
using VRage.Game;
using VRage.Game.Definitions.Animation;
using VRage.Game.Models;
using VRageMath;
using VRageRender.Animations;
using VRageRender.Models;
using VRage.Utils;

namespace SEOffline
{
    /// <summary>
    /// dump-character DEFINITION OUTDIR [--mod DIR|ID]... [--clip NAME[@SECONDS]]... [--var NAME=VALUE]... [--plugin DLL]...: a character as the game draws it,
    /// for SE Character Viewer. --list prints the character definitions, animations and asset modifiers instead.
    ///   character.bin  float32 per vertex: position (3), normal (3), uv (2), bones (4), weights (4); three vertices a
    ///                  triangle, in model space (metres), as authored (the bind pose)
    ///   character.json {definition, model, content and mod (a mod's), animation_controller, disabled_in_first_person,
    ///                   materials: [{name, technique, textures{slot: path}}], parts: [{m, first, count}],
    ///                   bones: [{name, parent, bind, absolute, skin}] (16 floats each, row-major, row vectors),
    ///                   skins: {subtype: {metal_colorable, default_colour, content, textures{material: {type: path}}}},
    ///                   clips: [{name, source, clip, duration, times, offset}], check: {...}}
    ///   poses.bin      float32: for each clip and time, each bone's absolute transform (16, row-major)
    /// The game's own math throughout: a vertex's blend index picks a bone through the model's skeleton list
    /// (Animations.Skeleton, as MySkinningComponent does); bones are MyCharacterBone, built as
    /// MySkinnedEntity.ObtainBones builds them, so skin = SkinTransform (the inverse bind absolute) and a pose's skinning
    /// matrix is skin × absolute. A clip is sampled by the game's own MyAnimationController and MyAnimationTreeNodeTrack,
    /// so the patches of plugins loaded with --plugin apply; bones it doesn't name keep the rest pose (the controller's
    /// pool), and the result goes through MyCharacterBone.SetCompleteTransform and ComputeAbsoluteTransforms, as
    /// MyAnimationControllerComponent does. Without --clip the authored pose is the bind pose.
    /// The check: each weighted vertex lies near the bone its largest weight names; exit 3 when it doesn't.
    /// </summary>
    public static class CharacterDump
    {
        const float SamplesPerSecond = 30f;
        const float NearBone = 0.5f;
        const float MedianNear = 0.2f;
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        public static int List()
        {
            Console.WriteLine("characters:");
            // by Name, as the game keys its characters (MyDefinitionManager: outputCharacters[Name]); mods often
            // reuse the subtype Default_Astronaut with a Name of their own
            foreach (var d in MyDefinitionManager.Static.Characters.OrderBy(NameOf))
                Console.WriteLine("  " + NameOf(d) + "  " + d.Model + ModOf(d));
            Console.WriteLine("animations:");
            foreach (var a in MyDefinitionManager.Static.GetAnimationDefinitions().OrderBy(a => a.Id.SubtypeName))
                Console.WriteLine("  " + a.Id.SubtypeName + "  " + a.AnimationModel + " #" + a.ClipIndex + ModOf(a));
            Console.WriteLine("asset modifiers:");
            foreach (var m in MyDefinitionManager.Static.GetAssetModifierDefinitions().OrderBy(m => m.Id.SubtypeName))
                Console.WriteLine("  " + m.Id.SubtypeName + "  " + (m.Textures == null ? 0 : m.Textures.Count) + " textures" + ModOf(m));
            return 0;
        }

        static string NameOf(MyCharacterDefinition d)
        {
            return string.IsNullOrEmpty(d.Name) ? d.Id.SubtypeName : d.Name;
        }

        public static int Run(string name, string outDir, IList<string> clips, IDictionary<string, float> variables = null)
        {
            var all = MyDefinitionManager.Static.Characters.ToList();
            var def = all.FirstOrDefault(d => NameOf(d).Equals(name, StringComparison.OrdinalIgnoreCase))
                      ?? all.FirstOrDefault(d => d.Id.SubtypeName.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (def == null)
            {
                Console.Error.WriteLine("no character '" + name + "' (dump-character --list shows them)");
                return 2;
            }
            var model = MyModels.GetModelOnlyData(def.Model);
            // as MySkinnedEntity.ObtainBones: LoadData drops the bones of a model whose animation block has no clips
            // (the female astronaut), so the game loads them again
            if (model != null && model.Bones == null)
                model.LoadAnimationData(true);
            if (model == null || model.Bones == null || model.Bones.Length == 0)
            {
                Console.Error.WriteLine("model " + def.Model + " has no bones: not a skinned character");
                return 2;
            }
            var skeleton = model.Animations != null && model.Animations.Skeleton != null && model.Animations.Skeleton.Count > 0
                ? model.Animations.Skeleton : null;
            var bones = Bones(model);
            if (bones == null)
                return 2;

            Directory.CreateDirectory(outDir);
            var materials = new List<string>();
            var materialIndex = new Dictionary<string, int>();
            var materialNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parts = new List<string>();
            var near = new List<float>();
            var nearRaw = new List<float>();
            long weighted = 0, outOfSkeleton = 0, vertices = 0;
            using (var bin = new BinaryWriter(File.Create(Path.Combine(outDir, "character.bin"))))
            {
                bool uv = model.LoadTexCoordData() && model.TexCoords != null;
                foreach (var mesh in model.GetMeshList())
                {
                    if (mesh.TriCount <= 0)
                        continue;
                    long first = vertices;
                    for (int t = mesh.TriStart; t < mesh.TriStart + mesh.TriCount; t++)
                    {
                        var tri = model.GetTriangle(t);
                        var blend = model.GetBoneIndicesWeights(t);
                        var ids = new[] { tri.I0, tri.I1, tri.I2 };
                        for (int k = 0; k < 3; k++)
                        {
                            Vector4UByte idx = default(Vector4UByte);
                            Vector4 w = default(Vector4);
                            if (blend.HasValue)
                            {
                                var v = k == 0 ? blend.Value.Vertex0 : k == 1 ? blend.Value.Vertex1 : blend.Value.Vertex2;
                                idx = v.Indices;
                                w = v.Weights;
                            }
                            var p = model.GetVertex(ids[k]);
                            var n = Vector3.Normalize(model.GetVertexNormal(ids[k]));
                            var raw = new[] { (int)idx.X, (int)idx.Y, (int)idx.Z, (int)idx.W };
                            var wt = new[] { w.X, w.Y, w.Z, w.W };
                            var mapped = new int[4];
                            for (int j = 0; j < 4; j++)
                            {
                                if (skeleton == null)
                                    mapped[j] = raw[j];
                                else if (raw[j] < skeleton.Count)
                                    mapped[j] = skeleton[raw[j]];
                                else
                                {
                                    mapped[j] = 0;
                                    if (wt[j] > 0)
                                        outOfSkeleton++;
                                }
                            }
                            int top = Array.IndexOf(wt, wt.Max());
                            if (wt[top] > 0)
                            {
                                weighted++;
                                near.Add(Vector3.Distance(p, bones[Clamp(mapped[top], bones)].AbsoluteTransform.Translation));
                                nearRaw.Add(Vector3.Distance(p, bones[Clamp(raw[top], bones)].AbsoluteTransform.Translation));
                            }
                            bin.Write(p.X); bin.Write(p.Y); bin.Write(p.Z);
                            bin.Write(n.X); bin.Write(n.Y); bin.Write(n.Z);
                            if (uv && ids[k] < model.TexCoords.Length)
                            {
                                var tc = model.TexCoords[ids[k]].ToVector2();
                                bin.Write(tc.X); bin.Write(tc.Y);
                            }
                            else
                            {
                                bin.Write(0f); bin.Write(0f);
                            }
                            for (int j = 0; j < 4; j++)
                                bin.Write((float)mapped[j]);
                            for (int j = 0; j < 4; j++)
                                bin.Write(wt[j]);
                            vertices++;
                        }
                    }
                    if (mesh.Material != null && mesh.Material.Name != null)
                        materialNames.Add(mesh.Material.Name);
                    parts.Add("{\"m\": " + Material(mesh.Material, materials, materialIndex) + ", \"first\": " + first
                        + ", \"count\": " + (vertices - first) + "}");
                }
            }

            var clipEntries = new List<string>();
            int clipFailures = 0;
            using (var poses = new BinaryWriter(File.Create(Path.Combine(outDir, "poses.bin"))))
            {
                long offset = 0;
                foreach (var spec in clips)
                {
                    string error;
                    var entry = Clip(spec, bones, poses, ref offset, variables, out error);
                    if (entry == null)
                    {
                        clipFailures++;
                        Console.Error.WriteLine("clip " + spec + ": " + error);
                        continue;
                    }
                    clipEntries.Add(entry);
                }
            }

            // a vertex's main bone is the joint it turns about, so it may lie a limb's length away: half must be within
            // 0.2 m and 95 in 100 within a limb's length
            float median = Percentile(near, 0.5f), p95 = Percentile(near, 0.95f), rawMedian = Percentile(nearRaw, 0.5f);
            bool identity = skeleton == null || skeleton.Select((b, i) => b == i).All(x => x);
            bool nearBones = median <= MedianNear && p95 <= NearBone && median <= rawMedian && outOfSkeleton == 0;
            string check = "{\"weighted_vertices\": " + weighted + ", \"median_from_bone\": " + F(median) + ", \"p95_from_bone\": " + F(p95)
                           + ", \"median_reading_indices_as_bones\": " + F(rawMedian) + ", \"skeleton_list\": " + (skeleton != null ? skeleton.Count : 0) + ", \"skeleton_list_is_identity\": " + (identity ? "true" : "false")
                           + ", \"indices_outside_skeleton_list\": " + outOfSkeleton + ", \"ok\": " + (nearBones ? "true" : "false") + "}";
            bool fromMod = def.Context != null && !def.Context.IsBaseGame;
            var json = "{\"definition\": " + Str(NameOf(def)) + ", \"subtype\": " + Str(def.Id.SubtypeName) + ", \"model\": " + Str(def.Model)
                       + (fromMod ? ", \"content\": " + Str(def.Context.ModPath ?? "") + ", \"mod\": " + Str(def.Context.ModName ?? "") : "")
                       + ", \"animation_controller\": " + Str(def.AnimationController ?? "")
                       + ", \"disabled_in_first_person\": [" + string.Join(", ", (def.MaterialsDisabledIn1st ?? new string[0]).Select(Str)) + "]"
                       + ", \"vertices\": " + vertices
                       + ",\n \"materials\": [" + string.Join(",\n  ", materials) + "]"
                       + ",\n \"parts\": [" + string.Join(", ", parts) + "]"
                       + ",\n \"bones\": [" + string.Join(",\n  ", bones.Select(b => "{\"name\": " + Str(b.Name) + ", \"parent\": " + (b.Parent != null ? b.Parent.Index : -1)
                           + ", \"bind\": " + M(b.BindTransform) + ", \"absolute\": " + M(b.AbsoluteTransform) + ", \"skin\": " + M(b.SkinTransform) + "}")) + "]"
                       + ",\n \"skins\": {" + string.Join(",\n  ", Skins(materialNames)) + "}"
                       + ",\n \"clips\": [" + string.Join(",\n  ", clipEntries) + "]"
                       + ",\n \"check\": " + check + "}\n";
            File.WriteAllText(Path.Combine(outDir, "character.json"), json);
            Console.WriteLine(NameOf(def) + ": " + vertices + " vertices, " + bones.Length + " bones, " + materials.Count
                + " materials, " + clipEntries.Count + " clips; vertices from their main bone: median " + F(median) + " m, 95% within " + F(p95)
                + " m (median " + F(rawMedian) + " m reading blend indices as bone numbers)");
            if (!nearBones)
            {
                Console.Error.WriteLine("check failed: median " + F(median) + " m from the main bone (limit " + F(MedianNear) + "), 95% within " + F(p95)
                    + " m (limit " + F(NearBone) + "), against a median of " + F(rawMedian) + " m reading indices as bones, " + outOfSkeleton + " weighted indices outside the skeleton list");
                return 3;
            }
            return clipFailures > 0 ? 3 : 0;
        }

        /// <summary>The model's bones as MySkinnedEntity.ObtainBones builds them (parents first).</summary>
        static MyCharacterBone[] Bones(MyModel model)
        {
            var src = model.Bones;
            var relative = new Matrix[src.Length];
            var absolute = new Matrix[src.Length];
            var bones = new MyCharacterBone[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                var b = src[i];
                if (b.Parent >= i)
                {
                    Console.Error.WriteLine("bone " + b.Name + " comes before its parent: not the order the game expects");
                    return null;
                }
                bones[i] = new MyCharacterBone(b.Name, b.Parent >= 0 ? bones[b.Parent] : null, b.Transform, i, relative, absolute);
            }
            return bones;
        }

        /// <summary>
        /// Samples one clip: NAME an animation definition's subtype (Animations.sbc) or a model path (.mwm) with an
        /// optional "#INDEX"; "@SECONDS" one time, else every 1/30 s over its length. Returns its JSON entry.
        /// </summary>
        static string Clip(string spec, MyCharacterBone[] bones, BinaryWriter poses, ref long offset,
                           IDictionary<string, float> variables, out string error)
        {
            error = null;
            double? at = null;
            int atSign = spec.LastIndexOf('@');
            string name = spec;
            if (atSign > 0)
            {
                double t;
                if (!double.TryParse(spec.Substring(atSign + 1), NumberStyles.Float, C, out t) || double.IsNaN(t))
                {
                    error = "the time after @ isn't a number";
                    return null;
                }
                at = t;
                name = spec.Substring(0, atSign);
            }
            string path;
            int index = 0;
            if (name.EndsWith(".mwm", StringComparison.OrdinalIgnoreCase) || name.Contains("#"))
            {
                int hash = name.LastIndexOf('#');
                path = hash > 0 ? name.Substring(0, hash) : name;
                if (hash > 0 && !int.TryParse(name.Substring(hash + 1), NumberStyles.Integer, C, out index))
                {
                    error = "the clip number after # isn't a number";
                    return null;
                }
            }
            else
            {
                var anim = MyDefinitionManager.Static.GetAnimationDefinitions()
                    .FirstOrDefault(a => a.Id.SubtypeName.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (anim == null)
                {
                    error = "no animation definition '" + name + "' (dump-character --list shows them)";
                    return null;
                }
                path = anim.AnimationModel;
                index = anim.ClipIndex;
            }
            var model = MyModels.GetModelOnlyAnimationData(path);
            var list = model == null || model.Animations == null ? null : model.Animations.Clips;
            if (list == null || index < 0 || index >= list.Count)
            {
                error = path + " has no clip " + index;
                return null;
            }
            var clip = list[index];
            var times = new List<double>();
            if (at.HasValue)
                times.Add(Math.Max(0, Math.Min(clip.Duration, at.Value)));
            else
            {
                int count = Math.Max(1, (int)Math.Ceiling(clip.Duration * SamplesPerSecond));
                for (int i = 0; i <= count; i++)
                    times.Add(Math.Min(clip.Duration, i / SamplesPerSecond));
            }

            // Sampled through the game's own animation code, so plugins' patches on it apply: a one-layer
            // MyAnimationController whose only state is a MyAnimationTreeNodeTrack holding the clip, set to each time
            // and updated with no time step. The pool's default pose is the bind pose, so bones the clip doesn't name
            // keep it. The result goes through SetCompleteTransform and ComputeAbsoluteTransforms, as
            // MyAnimationControllerComponent.FinishUpdate and UpdateTransformations do.
            var sorted = bones.OrderBy(b => b.Depth).ToArray();
            var controller = new MyAnimationController();
            if (variables != null)                      // as the character sets them (sitting, ladder, crouch...)
                foreach (var v in variables)
                    controller.Variables.SetValue(MyStringId.GetOrCompute(v.Key), v.Value);
            controller.ResultBonesPool.Reset(bones);
            var layer = controller.CreateLayer("Body");
            var node = new MyAnimationStateMachineNode("Clip", clip);
            var track = (MyAnimationTreeNodeTrack)node.RootAnimationNode;
            track.Loop = false;
            layer.AddNode(node);
            layer.SetState("Clip");
            long start = offset;
            try
            {
                foreach (var time in times)
                {
                    track.SetLocalTimeNormalized(clip.Duration > 0 ? (float)(time / clip.Duration) : 0f);
                    var data = new MyAnimationUpdateData
                    {
                        DeltaTimeInSeconds = 0,
                        DeltaTimeInSecondsForMainLayer = 0,
                        CharacterBones = bones,
                    };
                    controller.Update(ref data);
                    var result = data.BonesResult;
                    if (result == null || result.Length != bones.Length)
                    {
                        error = "the game's animation controller gave no pose";
                        return null;
                    }
                    for (int i = 0; i < bones.Length; i++)
                        bones[i].SetCompleteTransform(ref result[i].Translation, ref result[i].Rotation);
                    MyCharacterBone.ComputeAbsoluteTransforms(sorted);
                    foreach (var bone in bones)
                        WriteMatrix(poses, bone.AbsoluteTransform);
                    offset += bones.Length;
                }
            }
            finally
            {
                // back to the bind pose for the next clip and for the bones written to character.json
                foreach (var bone in bones)
                    bone.SetCompleteBindTransform();
                MyCharacterBone.ComputeAbsoluteTransforms(sorted);
            }
            return "{\"name\": " + Str(name) + ", \"source\": " + Str(path) + ", \"clip\": " + Str(clip.Name ?? "") + ", \"duration\": "
                   + F((float)clip.Duration) + ", \"times\": [" + string.Join(", ", times.Select(t => F((float)t))) + "], \"offset\": " + start + "}";
        }

        /// <summary>Asset modifiers that change at least one of the model's materials, by material and texture type.</summary>
        static IEnumerable<string> Skins(HashSet<string> materialNames)
        {
            foreach (var m in MyDefinitionManager.Static.GetAssetModifierDefinitions().OrderBy(m => m.Id.SubtypeName))
            {
                if (m.Textures == null)
                    continue;
                var byMaterial = m.Textures.Where(t => t.Location != null && materialNames.Contains(t.Location))
                    .GroupBy(t => t.Location).ToList();
                if (byMaterial.Count == 0)
                    continue;
                bool fromMod = m.Context != null && !m.Context.IsBaseGame;
                var colour = m.DefaultColor.HasValue ? "[" + m.DefaultColor.Value.R + ", " + m.DefaultColor.Value.G + ", " + m.DefaultColor.Value.B + "]" : "null";
                yield return Str(m.Id.SubtypeName) + ": {\"metal_colorable\": " + (m.MetalnessColorable ? "true" : "false")
                             + ", \"default_colour\": " + colour + (fromMod ? ", \"content\": " + Str(m.Context.ModPath ?? "") : "")
                             + ", \"textures\": {" + string.Join(", ", byMaterial.Select(g => Str(g.Key) + ": {"
                                 + string.Join(", ", g.Select(t => Str(t.Type.ToString()) + ": " + Str(t.Filepath ?? ""))) + "}")) + "}}";
            }
        }

        static string Material(MyMeshMaterial m, List<string> materials, Dictionary<string, int> index)
        {
            var textures = m == null || m.Textures == null ? "" : string.Join(", ",
                m.Textures.OrderBy(t => t.Key).Select(t => Str(t.Key) + ": " + Str(t.Value ?? "")));
            string json = "{\"name\": " + Str(m == null ? "" : m.Name ?? "") + ", \"technique\": " + Str(m == null ? "MESH" : m.DrawTechnique.ToString())
                          + ", \"textures\": {" + textures + "}}";
            int idx;
            if (!index.TryGetValue(json, out idx))
            {
                idx = materials.Count;
                materials.Add(json);
                index[json] = idx;
            }
            return idx.ToString(C);
        }

        static float Percentile(List<float> values, float at)
        {
            if (values.Count == 0)
                return 0f;
            var sorted = values.OrderBy(v => v).ToList();
            return sorted[Math.Min(sorted.Count - 1, (int)(at * sorted.Count))];
        }

        static int Clamp(int bone, MyCharacterBone[] bones) => Math.Max(0, Math.Min(bones.Length - 1, bone));

        static void WriteMatrix(BinaryWriter w, Matrix m)
        {
            foreach (var f in new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 })
                w.Write(f);
        }

        static string ModOf(MyDefinitionBase d) =>
            d.Context != null && !d.Context.IsBaseGame ? "  (mod " + (d.Context.ModName ?? "?") + ")" : "";

        static string F(float f) => f.ToString("R", C);
        static string M(Matrix m) => "[" + string.Join(", ", new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }.Select(F)) + "]";
        static string Str(string s) => JsonText.Str(s);
    }
}
