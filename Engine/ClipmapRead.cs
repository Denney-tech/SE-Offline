using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Engine.Voxels.Planet;
using Sandbox.Game.Entities;
using VRage.Entities.Components;
using VRage.Game.Components;
using VRage.Game.Voxels;
using VRage.Voxels;
using VRage.Voxels.Clipmap;
using VRage.Voxels.DualContouring;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    /// voxel-read --clipmap QUALITY --camera X Y Z: what the game's voxel clipmap asks of a storage
    /// when a camera first arrives at a spot, at one voxel quality (0 low .. 3 extreme, or "all").
    /// It takes the game's own presets (MyVoxelClipmapSettingsPresets: planets use PlanetSettings,
    /// everything else NormalSettings) and a clipmap of the game's (MyVoxelClipmap) over the storage,
    /// and has each of its rings updated for the camera, finest first: the rings lay themselves out
    /// and test their cells against the storage, one after another as on the render thread. What
    /// they then ask to have meshed is read off them, and each mixed cell is meshed by the game's mesher (MyDualContouringMesher, content then
    /// material reads), on worker threads as the mesh jobs run. No render, no cell cache.
    /// </summary>
    public static class ClipmapRead
    {
        /// <summary>-1: off; 0..3 one quality; 4 all four.</summary>
        public static int Quality = -1;

        /// <summary>Camera, storage metres (LOD 0 voxels from the storage's corner).</summary>
        public static Vector3I Camera;

        private static readonly string[] Names = { "LOW", "NORMAL", "HIGH", "EXTREME" };

        /// <summary>False when a cell could not be meshed.</summary>
        public static bool Run(IMyStorage storage, int repeat)
        {
            bool planet = storage.DataProvider is MyPlanetStorageProvider;
            var presets = planet ? MyVoxelClipmapSettingsPresets.PlanetSettings : MyVoxelClipmapSettingsPresets.NormalSettings;
            Console.WriteLine("camera ({0}, {1}, {2}); {3} presets", Camera.X, Camera.Y, Camera.Z, planet ? "planet" : "normal (asteroid)");
            int first = Quality == 4 ? 0 : Quality, last = Quality == 4 ? 3 : Quality;
            bool ok = true;
            for (int q = first; q <= last; q++)
                for (int pass = 1; pass <= repeat; pass++)
                    ok &= RunOne(storage, presets[q], Names[q], pass);
            return ok;
        }

        private static bool RunOne(IMyStorage storage, MyVoxelClipmapSettings settings, string name, int pass)
        {
            int cellSize = 1 << settings.CellSizeLg2;
            var rings = Rings(storage, settings, out int[] ranges);
            int lods = rings.Length;
            var mixed = new List<KeyValuePair<int, Vector3I>>();
            var ringCells = new int[lods];
            var ringMixed = new int[lods];
            var ringTests = new long[lods];
            var update = rings.GetValue(0).GetType().GetMethod("Update");
            var camera = new object[] { new Vector3L(Camera.X, Camera.Y, Camera.Z) };
            var swPlan = Stopwatch.StartNew();
            for (int lod = 0; lod < lods; lod++)
            {
                object ring = rings.GetValue(lod);
                long tests = Stopwatch.GetTimestamp();
                update.Invoke(ring, camera);
                ringTests[lod] = Stopwatch.GetTimestamp() - tests;
                var wanted = (HashSet<Vector3I>)ring.GetType().GetField("m_cellsAdd", Any).GetValue(ring);      // to mesh
                var settled = (ICollection)ring.GetType().GetField("m_cells", Any).GetValue(ring);              // all rock or all air
                ringMixed[lod] = wanted.Count;
                ringCells[lod] = wanted.Count + settled.Count;
                mixed.AddRange(wanted.Select(cell => new KeyValuePair<int, Vector3I>(lod, cell)));
            }
            swPlan.Stop();

            // the mesh jobs
            long vertices = 0;
            int meshes = 0;
            var ringMeshes = new int[lods];
            var ringTicks = new long[lods];
            var errors = new Dictionary<string, int>();
            var swMesh = Stopwatch.StartNew();
            Parallel.For(0, mixed.Count, i =>
            {
                int lod = mixed[i].Key;
                var min = mixed[i].Value * cellSize;
                long start = Stopwatch.GetTimestamp();
                try
                {
                    var result = MyDualContouringMesher.Static.Calculate(storage, lod, min, min + cellSize, MyStorageDataTypeFlags.ContentAndMaterial, MyVoxelRequestFlags.Postprocess);
                    if (result.MeshProduced)
                    {
                        Interlocked.Add(ref vertices, result.Mesh.VertexCount);
                        Interlocked.Increment(ref meshes);
                        Interlocked.Increment(ref ringMeshes[lod]);
                        result.Mesh.Dispose();
                    }
                }
                catch (Exception e)
                {
                    string where = e.GetType().Name + ": " + e.Message;
                    lock (errors)
                        errors[where] = errors.TryGetValue(where, out int n) ? n + 1 : 1;
                }
                Interlocked.Add(ref ringTicks[lod], Stopwatch.GetTimestamp() - start);
            });
            swMesh.Stop();

            Console.WriteLine("{0} pass {1}: {2}-voxel cells, {3} LODs, LOD0 range {4} m; rings {5:N0} cells, {6:N0} mixed, {7:N0} meshed ({8:N0} vertices); intersect tests {9:F2} s, meshing {10:F2} s ({11:F1} s of work on {12} threads)",
                name, pass, cellSize, lods, ranges[0], Sum(ringCells), mixed.Count, meshes, vertices, swPlan.Elapsed.TotalSeconds, swMesh.Elapsed.TotalSeconds,
                Sum(ringTicks) / (double)Stopwatch.Frequency, Environment.ProcessorCount);
            for (int lod = 0; lod < lods; lod++)
                if (ringCells[lod] > 0)
                    Console.WriteLine("  LOD {0,2} ({1,6} m cells, range {2,10}): {3,6:N0} cells, {4,6:N0} mixed, {5,6:N0} meshed; tests {6,7:F2} s, meshing {7,7:F2} s of work",
                        lod, cellSize << lod, ranges[lod] == int.MaxValue ? "all" : ranges[lod] + " m", ringCells[lod], ringMixed[lod], ringMeshes[lod], ringTests[lod] / (double)Stopwatch.Frequency, ringTicks[lod] / (double)Stopwatch.Frequency);
            foreach (var e in errors)
                Console.WriteLine("  EXCEPTION x{0}: {1}", e.Value, e.Key);
            return errors.Count == 0;
        }

        /// <summary>The rings of a clipmap of the game's over this storage, and the range of each.</summary>
        private static Array Rings(IMyStorage storage, MyVoxelClipmapSettings settings, out int[] ranges)
        {
            const string group = "SEOffline";
            MyVoxelClipmapSettings.SetSettingsForGroup(group, settings);
            // the clipmap reads the storage through its mesher component's entity: a voxel map with nothing else to it
            var map = (MyVoxelMap)FormatterServices.GetUninitializedObject(typeof(MyVoxelMap));
            typeof(MyVoxelBase).GetField("m_storageInternal", Any).SetValue(map, storage);
            var mesher = new MyVoxelMesherComponent();
            mesher.SetContainer(new MyEntityComponentContainer(map));
            var clipmap = new MyVoxelClipmap(storage.Size, MatrixD.Identity, mesher, null, Vector3D.Zero, group);
            ranges = (int[])typeof(MyVoxelClipmap).GetField("Ranges", Any).GetValue(clipmap);
            return (Array)typeof(MyVoxelClipmap).GetField("Rings", Any).GetValue(clipmap);
        }

        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static long Sum(int[] values)
        {
            long total = 0;
            foreach (var v in values)
                total += v;
            return total;
        }

        private static long Sum(long[] values)
        {
            long total = 0;
            foreach (var v in values)
                total += v;
            return total;
        }
    }
}
