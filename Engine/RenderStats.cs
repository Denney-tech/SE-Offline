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
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.Models;
using VRage.ObjectBuilders.Private;
using VRage.Utils;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    /// render-stats bp.sbc [--cells N,N...] [--out OUT.json] [--mod DIR|WORKSHOP_ID]...
    ///
    /// What SE1's renderer is handed for a blueprint, counted off the game's own live grids, with no renderer:
    /// - armour: the blueprint's grids are brought up live (GridScene), the game builds their armour and hides the faces
    ///   between neighbours itself, and the tiles left are the ones its render cells hold. For other cell sizes than the
    ///   game's (30 blocks) the same tiles are shared out over cells of that size from the same corner. Each (cell,
    ///   model, skin) is one instanced render entity, as in MyCubeGridRenderCell, and draws once per mesh part per pass.
    /// - other blocks: one render entity per model, plus one per subpart. These go to the newer pipeline
    ///   (GeometryStage2, MyInstanceComponent), which batches every visible instance of the same model and LOD into
    ///   one DrawIndexedInstanced per mesh part (MyInstanceLodGroup). So the cost that scales with block count is
    ///   per-instance CPU work each pass (cull, LOD, instance data, grouping), counted here as instance-parts, while
    ///   the draw calls are only one per distinct model mesh part (counted at LOD0, as batches).
    /// - a GPU-culled projection for armour: one indirect draw per (model, skin, LOD, mesh part) for the whole grid.
    ///
    /// Not counted: armour edge models (drawn only within 130 m large / 35 m small of the camera), lights, decals,
    /// transparent passes, and anything camera dependent (culling, occlusion, LOD choice). These are per-pass counts:
    /// the GBuffer pass draws them once, each shadow cascade again for what is in its frustum.
    /// </summary>
    public static class RenderStats
    {
        private static readonly CultureInfo C = CultureInfo.InvariantCulture;

        private sealed class ModelInfo
        {
            public int MeshParts;
            public int Lods;
            public List<string> Subparts = new List<string>();
        }

        private static readonly Dictionary<string, ModelInfo> Models = new Dictionary<string, ModelInfo>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Distinct model files used by model blocks and their subparts, across all grids (the batches).</summary>
        private static readonly HashSet<string> DistinctModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Model blocks by definition: (count, render entities, instance-parts per pass).</summary>
        private static readonly Dictionary<string, (int Count, int Entities, int Draws)> ByType = new Dictionary<string, (int, int, int)>();

        public static int Run(string path, int[] cellSizes, string outPath)
        {
            if (!MyObjectBuilderSerializerKeen.DeserializeXML(path, out MyObjectBuilder_Definitions defs) || defs?.ShipBlueprints == null
                || defs.ShipBlueprints.Length == 0)
            {
                Console.Error.WriteLine("could not deserialize a ship blueprint from " + path);
                return 1;
            }
            ByType.Clear();                                       // (a report each, however many a process makes)
            DistinctModels.Clear();
            var bp = defs.ShipBlueprints[0];
            var json = new StringBuilder();
            json.Append("{\n  \"blueprint\": ").Append(Str(bp.Id.SubtypeName)).Append(",\n  \"cell_sizes\": [")
                .Append(string.Join(", ", cellSizes)).Append("],\n  \"grids\": [\n");
            var totals = new Totals(cellSizes.Length);
            int unknown = 0;
            bool firstGrid = true;
            foreach (var grid in bp.CubeGrids)
            {
                var g = Grid(grid, cellSizes, ref unknown);
                totals.Add(g);
                if (!firstGrid)
                    json.Append(",\n");
                firstGrid = false;
                json.Append(g.Json(cellSizes));
            }
            json.Append("\n  ],\n  \"totals\": ").Append(totals.Json(cellSizes)).Append(",\n  \"unknown_blocks\": ").Append(unknown)
                .Append(",\n  \"distinct_models\": ").Append(DistinctModels.Count).Append(",\n  \"model_draw_batches\": ").Append(ModelBatches())
                .Append(",\n  \"model_blocks_by_type\": [\n")
                .Append(string.Join(",\n", ByType.OrderByDescending(kv => kv.Value.Draws).Select(kv => "    {\"block\": " + Str(kv.Key)
                    + ", \"count\": " + kv.Value.Count + ", \"entities\": " + kv.Value.Entities + ", \"draws\": " + kv.Value.Draws + "}")))
                .Append("\n  ]\n}\n");
            if (outPath != null)
            {
                File.WriteAllText(outPath, json.ToString());
            }
            Print(bp.Id.SubtypeName, totals, cellSizes, unknown);
            return 0;
        }

        private sealed class GridStats
        {
            public string Name;
            public bool Large;
            public int Blocks;
            public int ArmorBlocks;
            public int ModelBlocks;
            public int TilesTotal;
            public int TilesVisible;
            public int[] Cells;
            public int[] ArmorEntities;
            public int[] ArmorDraws;
            public int ModelEntities;
            public int ModelDraws;
            public int GpuBuckets;
            public int GpuDraws;

            public string Json(int[] sizes)
            {
                var sb = new StringBuilder();
                sb.Append("    {\"name\": ").Append(Str(Name)).Append(", \"size\": ").Append(Str(Large ? "large" : "small"))
                    .Append(", \"blocks\": ").Append(Blocks).Append(", \"armor_blocks\": ").Append(ArmorBlocks)
                    .Append(", \"model_blocks\": ").Append(ModelBlocks)
                    .Append(", \"armor_tiles\": ").Append(TilesTotal).Append(", \"armor_tiles_visible\": ").Append(TilesVisible)
                    .Append(", \"model_entities\": ").Append(ModelEntities).Append(", \"model_instance_parts\": ").Append(ModelDraws)
                    .Append(", \"gpu_buckets\": ").Append(GpuBuckets).Append(", \"gpu_armor_draws\": ").Append(GpuDraws)
                    .Append(", \"by_cell_size\": [");
                for (int i = 0; i < sizes.Length; i++)
                {
                    sb.Append(i == 0 ? "" : ", ").Append("{\"cell\": ").Append(sizes[i]).Append(", \"cells\": ").Append(Cells[i])
                        .Append(", \"armor_entities\": ").Append(ArmorEntities[i]).Append(", \"armor_draws\": ").Append(ArmorDraws[i]).Append('}');
                }
                return sb.Append("]}").ToString();
            }
        }

        private sealed class Totals
        {
            public int Grids, Blocks, ArmorBlocks, ModelBlocks, TilesTotal, TilesVisible, ModelEntities, ModelDraws, GpuDraws;
            public readonly int[] Cells, ArmorEntities, ArmorDraws;

            public Totals(int n)
            {
                Cells = new int[n];
                ArmorEntities = new int[n];
                ArmorDraws = new int[n];
            }

            public void Add(GridStats g)
            {
                Grids++;
                Blocks += g.Blocks;
                ArmorBlocks += g.ArmorBlocks;
                ModelBlocks += g.ModelBlocks;
                TilesTotal += g.TilesTotal;
                TilesVisible += g.TilesVisible;
                ModelEntities += g.ModelEntities;
                ModelDraws += g.ModelDraws;
                GpuDraws += g.GpuDraws;
                for (int i = 0; i < Cells.Length; i++)
                {
                    Cells[i] += g.Cells[i];
                    ArmorEntities[i] += g.ArmorEntities[i];
                    ArmorDraws[i] += g.ArmorDraws[i];
                }
            }

            public string Json(int[] sizes)
            {
                var sb = new StringBuilder();
                sb.Append("{\"grids\": ").Append(Grids).Append(", \"blocks\": ").Append(Blocks).Append(", \"armor_blocks\": ").Append(ArmorBlocks)
                    .Append(", \"model_blocks\": ").Append(ModelBlocks).Append(", \"armor_tiles\": ").Append(TilesTotal)
                    .Append(", \"armor_tiles_visible\": ").Append(TilesVisible).Append(", \"model_entities\": ").Append(ModelEntities)
                    .Append(", \"model_instance_parts\": ").Append(ModelDraws).Append(", \"gpu_armor_draws\": ").Append(GpuDraws).Append(", \"by_cell_size\": [");
                for (int i = 0; i < sizes.Length; i++)
                {
                    sb.Append(i == 0 ? "" : ", ").Append("{\"cell\": ").Append(sizes[i]).Append(", \"cells\": ").Append(Cells[i])
                        .Append(", \"armor_entities\": ").Append(ArmorEntities[i]).Append(", \"armor_draws\": ").Append(ArmorDraws[i]).Append('}');
                }
                return sb.Append("]}").ToString();
            }
        }

        private static GridStats Grid(MyObjectBuilder_CubeGrid grid, int[] cellSizes, ref int unknown)
        {
            float gridSize = MyDefinitionManager.Static.GetCubeSize(grid.GridSizeEnum);
            var s = new GridStats
            {
                Name = grid.DisplayName,
                Large = grid.GridSizeEnum == MyCubeSize.Large,
                Cells = new int[cellSizes.Length],
                ArmorEntities = new int[cellSizes.Length],
                ArmorDraws = new int[cellSizes.Length],
            };
            // blocks no loaded definition has: counted, and left out as the game leaves them out
            unknown += grid.CubeBlocks.RemoveAll(ob => !MyDefinitionManager.Static.TryGetCubeBlockDefinition(ob.GetId(), out _));
            s.Blocks = grid.CubeBlocks.Count;
            foreach (var ob in grid.CubeBlocks)
            {
                MyDefinitionManager.Static.TryGetCubeBlockDefinition(ob.GetId(), out var def);
                if (def.BlockTopology == MyBlockTopology.Cube)
                    continue;
                s.ModelBlocks++;
                int entities = s.ModelEntities, draws = s.ModelDraws;
                CountModel(def.Model, s);
                string key = def.Id.ToString().Replace("MyObjectBuilder_", "");
                ByType.TryGetValue(key, out var t);
                ByType[key] = (t.Count + 1, t.Entities + s.ModelEntities - entities, t.Draws + s.ModelDraws - draws);
            }
            var visible = new List<(string Model, MyStringHash Skin, Vector3 Position)>();
            Vector3 basePos;
            var live = GridScene.Load(grid);
            try
            {
                live.UpdateDirty(null, immediate: true);
                var drawn = new HashSet<MyCubePart>(live.RenderData.Cells.Values.SelectMany(c => c.CubeParts.Keys));
                basePos = (Vector3)typeof(MyCubeGridRenderData).GetField("m_basePos", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(live.RenderData);
                foreach (var block in live.CubeBlocks.Where(b => b.BlockDefinition.BlockTopology == MyBlockTopology.Cube && b.ShowParts))
                {
                    s.ArmorBlocks++;
                    for (var it = new Vector3I_RangeIterator(ref block.Min, ref block.Max); it.IsValid(); it.MoveNext())
                    {
                        if (!live.TryGetCube(it.Current, out MyCube cube))
                            continue;
                        s.TilesTotal += cube.Parts.Length;
                        visible.AddRange(cube.Parts.Where(drawn.Contains)
                            .Select(p => (p.Model.AssetName, block.SkinSubtypeId, (Vector3)p.InstanceData.LocalMatrix.Translation)));
                    }
                }
            }
            finally
            {
                GridScene.Close(live);
            }
            s.TilesVisible = visible.Count;
            for (int i = 0; i < cellSizes.Length; i++)
            {
                var entities = new HashSet<(Vector3I, string, MyStringHash)>();
                var cells = new HashSet<Vector3I>();
                foreach (var p in visible)
                {
                    var cell = Vector3I.Round((p.Position - basePos) / (cellSizes[i] * gridSize));
                    cells.Add(cell);
                    entities.Add((cell, p.Model, p.Skin));
                }
                s.Cells[i] = cells.Count;
                s.ArmorEntities[i] = entities.Count;
                s.ArmorDraws[i] = entities.Sum(e => Info(e.Item2).MeshParts);
            }
            foreach (var (model, skin) in visible.Select(p => (p.Model, p.Skin)).Distinct())
            {
                var info = Info(model);
                s.GpuBuckets++;
                s.GpuDraws += info.Lods * info.MeshParts;
            }
            return s;
        }

        private static void CountModel(string model, GridStats s)
        {
            if (string.IsNullOrEmpty(model))
                return;
            var info = Info(model);
            DistinctModels.Add(model);
            s.ModelEntities++;
            s.ModelDraws += info.MeshParts;
            foreach (var sub in info.Subparts)
                CountModel(sub, s);
        }

        /// <summary>Mesh parts at LOD0 (one draw each per pass), LOD count, and subpart model files.</summary>
        private static ModelInfo Info(string model)
        {
            if (Models.TryGetValue(model, out var info))
                return info;
            info = new ModelInfo { MeshParts = 1, Lods = 1 };
            Models[model] = info;
            try
            {
                var m = MyModels.GetModelOnlyData(model);
                if (m != null)
                {
                    info.MeshParts = Math.Max(1, m.GetMeshList()?.Count ?? 1);
                    info.Lods = 1 + (m.LODs?.Length ?? 0);
                }
                var dummies = MyModels.GetModelOnlyDummies(model)?.Dummies;
                if (dummies != null)
                {
                    foreach (var kv in dummies)
                    {
                        var data = new MyEntitySubpart.Data();
                        if (MyEntitySubpart.GetSubpartFromDummy(model, kv.Key, kv.Value, ref data) && !string.IsNullOrEmpty(data.File)
                            && !string.Equals(data.File, model, StringComparison.OrdinalIgnoreCase))
                            info.Subparts.Add(data.File);
                    }
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("model " + model + ": " + e.Message + " (counted as 1 mesh part)");
            }
            return info;
        }

        private static void Print(string name, Totals t, int[] sizes, int unknown)
        {
            Console.WriteLine(name + ": " + t.Grids + " grids, " + t.Blocks.ToString("N0", C) + " blocks ("
                + t.ArmorBlocks.ToString("N0", C) + " armour, " + t.ModelBlocks.ToString("N0", C) + " model blocks"
                + (unknown > 0 ? ", " + unknown + " unknown skipped" : "") + ")");
            Console.WriteLine("armour tiles: " + t.TilesTotal.ToString("N0", C) + ", visible after hidden-face removal: "
                + t.TilesVisible.ToString("N0", C));
            Console.WriteLine("model blocks: " + t.ModelEntities.ToString("N0", C) + " render entities incl. subparts, "
                + t.ModelDraws.ToString("N0", C) + " instance-parts the CPU handles per pass, batched into "
                + ModelBatches().ToString("N0", C) + " draws (" + DistinctModels.Count.ToString("N0", C) + " distinct models, at LOD0)");
            Console.WriteLine("armour by render cell size (draws per pass):");
            for (int i = 0; i < sizes.Length; i++)
            {
                Console.WriteLine("  " + sizes[i].ToString(C).PadLeft(4) + (sizes[i] == 30 ? " (game)" : "       ") + ": "
                    + t.Cells[i].ToString("N0", C).PadLeft(7) + " cells, " + t.ArmorEntities[i].ToString("N0", C).PadLeft(8)
                    + " instanced entities, " + t.ArmorDraws[i].ToString("N0", C).PadLeft(8) + " draws");
            }
            Console.WriteLine("armour if GPU-culled per grid (one indirect draw per model, skin, LOD, mesh part): "
                + t.GpuDraws.ToString("N0", C) + " draws per pass");
            Console.WriteLine("model blocks with the most instance-parts per pass (count x parts each):");
            foreach (var kv in ByType.OrderByDescending(kv => kv.Value.Draws).Take(12))
            {
                Console.WriteLine("  " + kv.Value.Draws.ToString("N0", C).PadLeft(8) + "  " + kv.Value.Count.ToString("N0", C).PadLeft(6)
                    + " x " + ((double)kv.Value.Draws / kv.Value.Count).ToString("0.#", C).PadLeft(4) + "  " + kv.Key);
            }
        }

        /// <summary>GeometryStage2's batches at LOD0: one DrawIndexedInstanced per mesh part of each distinct model.</summary>
        private static int ModelBatches() => DistinctModels.Sum(m => Info(m).MeshParts);

        private static string Str(string s) => JsonText.Str(s);
    }
}
