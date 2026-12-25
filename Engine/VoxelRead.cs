using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Engine.Voxels;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.GameSystems;
using Sandbox.Game.World;
using VRage.Collections;
using VRage.Game.Components;
using VRage.Voxels;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    /// Reads a whole voxel storage through the game's own providers, on worker threads as the
    /// clipmap mesh jobs do, and reports what it cost: rock found, time, memory, and any exception
    /// a provider threw (a throwing mesh job is what hangs a world at 100% on load).
    /// Works for seed-only asteroids (MyCompositeShapeProvider), planet storages
    /// (MyPlanetStorageProvider: heightmaps load from the game or the given mods) and plain octrees.
    /// </summary>
    public static class VoxelRead
    {
        private const int Chunk = 64;

        /// <summary>Also read materials and count solid voxels that got none (--materials).</summary>
        public static bool Materials;

        /// <summary>--slice: write a cross-section image and skip the full read.</summary>
        /// <summary>--surface X Y Z: probe a planet's surface answers at these storage positions and skip the read.</summary>
        public static readonly System.Collections.Generic.List<Vector3> SurfacePoints = new System.Collections.Generic.List<Vector3>();

        /// <summary>--probe TEXT: call the loaded plugins' OfflineProbe with the storage and skip the read.</summary>
        public static readonly System.Collections.Generic.List<string> Probes = new System.Collections.Generic.List<string>();

        public static string SlicePath;
        public static int SliceAxis, SliceAt;

        /// <param name="region">null for the whole storage, or x, y, z, edge in metres (LOD 0 voxels):
        /// the only way to read part of a planet at fine detail.</param>
        public static int Run(string file, int lod, int repeat, int[] region = null)
        {
            EnsurePlanetSystems();
            GC.Collect();
            long memBefore = GC.GetTotalMemory(true);
            long wsBefore = Process.GetCurrentProcess().WorkingSet64;
            var swLoad = Stopwatch.StartNew();
            var storage = MyStorageBase.LoadFromFile(file, null, false, false);
            if (storage == null)
            {
                Console.Error.WriteLine("error: could not load " + file);
                return 1;
            }
            Console.WriteLine("{0}: {1} m storage, provider {2}, loaded in {3:F2} s", Path.GetFileName(file), storage.Size.X,
                storage.DataProvider?.GetType().Name ?? "none", swLoad.Elapsed.TotalSeconds);

            if (Probes.Count > 0)
            {
                bool ran = true;
                foreach (var probe in Probes)
                    ran &= PluginHost.Probe(storage, probe);
                return ran ? 0 : 3;
            }
            if (ClipmapRead.Quality >= 0)
            {
                return ClipmapRead.Run(storage, repeat) ? 0 : 3;
            }
            if (SurfacePoints.Count > 0)
            {
                return SurfaceProbe.Run(storage, SurfacePoints) ? 0 : 3;
            }
            if (SlicePath != null)
            {
                VoxelSlice.Write(storage, SlicePath, lod, SliceAxis, SliceAt, region);
                return 0;
            }
            var span = region == null ? storage.Size : new Vector3I(region[3]);
            var first = region == null ? Vector3I.Zero : new Vector3I(region[0] >> lod, region[1] >> lod, region[2] >> lod);
            var origin = region == null ? Vector3I.Zero : new Vector3I(region[0], region[1], region[2]);
            var end = origin + span - 1 >> lod;                                               // the voxel its last metre is in
            var voxels = end - first + 1;
            var cells = (voxels + (Chunk - 1)) / Chunk;                                       // the last ones may be smaller
            if (region != null)
                Console.WriteLine("region: {0} m cube at ({1}, {2}, {3})", region[3], region[0], region[1], region[2]);
            for (int pass = 1; pass <= repeat; pass++)
            {
                long solid = 0, partial = 0, noMaterial = 0;
                var surfaceMaterials = new long[256];
                var solidMaterials = new long[256];
                int nonEmptyChunks = 0;
                var errors = new ConcurrentDictionary<string, int>();
                var sw = Stopwatch.StartNew();
                Parallel.For(0, cells.X * cells.Y, slab =>
                {
                    var data = new MyStorageData();
                    for (int z = 0; z < cells.Z; z++)
                    {
                        var min = first + new Vector3I(slab / cells.Y, slab % cells.Y, z) * Chunk;
                        var max = Vector3I.Min(min + (Chunk - 1), end);
                        try
                        {
                            data.Resize(min, max);
                            var flags = (MyVoxelRequestFlags)0;
                            storage.ReadRange(data, MyStorageDataTypeFlags.Content, lod, min, max, ref flags);
                            if ((flags & MyVoxelRequestFlags.EmptyData) != 0)
                                continue;
                            long s = 0, p = 0, m = 0;
                            int len = (max - min + 1).Size;
                            for (int i = 0; i < len; i++)
                            {
                                byte c = data.Content(i);
                                if (c >= 128) s++;
                                if (c != 0 && c != 255) p++;
                            }
                            if (s + p > 0 && Materials)
                            {
                                // as the mesher does: a second read for material, content already in the buffer
                                var mflags = MyVoxelRequestFlags.ConsiderContent;
                                storage.ReadRange(data, MyStorageDataTypeFlags.Material, lod, min, max, ref mflags);
                                for (int i = 0; i < len; i++)
                                {
                                    byte c = data.Content(i);
                                    if (c >= 128 && data.Material(i) == byte.MaxValue) m++;
                                    if (c != 0 && c != 255)
                                        Interlocked.Increment(ref surfaceMaterials[data.Material(i)]);
                                    if (c >= 128)
                                        Interlocked.Increment(ref solidMaterials[data.Material(i)]);
                                }
                                Interlocked.Add(ref noMaterial, m);
                            }
                            if (s + p > 0)
                            {
                                Interlocked.Add(ref solid, s);
                                Interlocked.Add(ref partial, p);
                                Interlocked.Increment(ref nonEmptyChunks);
                            }
                        }
                        catch (Exception e)
                        {
                            string where = e.GetType().Name + ": " + e.Message + " @ " + (e.TargetSite?.DeclaringType?.Name ?? "?") + "." + e.TargetSite?.Name;
                            errors.AddOrUpdate(where, 1, (k, v) => v + 1);
                        }
                    }
                });
                double metres = Math.Pow(1 << lod, 3);
                Console.WriteLine("pass {0}: LOD {1} ({2} m voxels), {3:F1} s, {4} of {5} chunks have rock, solid volume {6:F3} km3, surface voxels {7:N0}",
                    pass, lod, 1 << lod, sw.Elapsed.TotalSeconds, nonEmptyChunks, cells.X * cells.Y * cells.Z, solid * metres / 1e9, partial);
                if (Materials)
                {
                    Console.WriteLine("  solid voxels without a material: {0:N0}", noMaterial);
                    // what the surface (the voxels the mesher draws) is made of
                    long all = 0;
                    foreach (var n in surfaceMaterials)
                        all += n;
                    var top = new System.Collections.Generic.List<int>();
                    for (int k = 0; k < 256; k++)
                        if (surfaceMaterials[k] > 0) top.Add(k);
                    top.Sort((a, b) => surfaceMaterials[b].CompareTo(surfaceMaterials[a]));
                    var parts = new System.Collections.Generic.List<string>();
                    foreach (int k in top)
                    {
                        if (parts.Count == 8) break;
                        string name = k == byte.MaxValue ? "none" : (Sandbox.Definitions.MyDefinitionManager.Static.GetVoxelMaterialDefinition((byte)k)?.Id.SubtypeName ?? "#" + k);
                        parts.Add(string.Format("{0} {1:0.0}%", name, surfaceMaterials[k] * 100.0 / Math.Max(1, all)));
                    }
                    Console.WriteLine("  surface materials: {0}", string.Join(", ", parts));
                    Console.WriteLine("  solid materials (whole volume): {0}", Shares(solidMaterials, 12));
                }
                foreach (var e in errors)
                    Console.WriteLine("  EXCEPTION x{0}: {1}", e.Value, e.Key);
                if (errors.Count > 0)
                    return 3;
            }
            GC.Collect();
            Console.WriteLine("memory held after reading: managed +{0:N0} MB, working set +{1:N0} MB",
                (GC.GetTotalMemory(true) - memBefore) >> 20, (Process.GetCurrentProcess().WorkingSet64 - wsBefore) >> 20);
            GC.KeepAlive(storage);
            return 0;
        }

        /// <summary>The largest shares of a material count, by name.</summary>
        private static string Shares(long[] counts, int most)
        {
            long all = 0;
            foreach (var n in counts)
                all += n;
            var order = new System.Collections.Generic.List<int>();
            for (int k = 0; k < 256; k++)
                if (counts[k] > 0) order.Add(k);
            order.Sort((a, b) => counts[b].CompareTo(counts[a]));
            var parts = new System.Collections.Generic.List<string>();
            foreach (int k in order)
            {
                if (parts.Count == most) break;
                string name = k == byte.MaxValue ? "none" : (Sandbox.Definitions.MyDefinitionManager.Static.GetVoxelMaterialDefinition((byte)k)?.Id.SubtypeName ?? "#" + k);
                parts.Add(string.Format("{0} {1:0.###}%", name, counts[k] * 100.0 / Math.Max(1, all)));
            }
            return string.Join(", ", parts);
        }

        /// <summary>The stand-in session has no components. Planet storages need two: the heightmap
        /// cache and the planet-type register (MaxPlanets check).</summary>
        public static void EnsurePlanetSystems()
        {
            var session = MySession.Static;
            if (session.Settings.MaxPlanets < 99)
                session.Settings.MaxPlanets = 99;
            var field = typeof(MySession).GetField("m_sessionComponents", BindingFlags.NonPublic | BindingFlags.Instance);
            var comps = (CachingDictionary<Type, MySessionComponentBase>)field.GetValue(session);
            if (comps == null)
            {
                comps = new CachingDictionary<Type, MySessionComponentBase>();
                field.SetValue(session, comps);
            }
            foreach (var type in new[] { typeof(MyHeightMapLoadingSystem), typeof(MyPlanets) })
            {
                if (comps.ContainsKey(type))
                    continue;
                var comp = (MySessionComponentBase)Activator.CreateInstance(type);
                var weak = (WeakReference<VRage.Game.ModAPI.IMySession>)typeof(MySessionComponentBase)
                    .GetField("m_session", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(comp);
                weak.SetTarget(session);
                comp.LoadData();
                comps.Add(type, comp, immediate: true);
            }
        }
    }
}
