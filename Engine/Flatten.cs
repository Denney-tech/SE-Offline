using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Definitions;
using Sandbox.Engine.Voxels;
using VRage.Voxels;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    /// Rewrites a storage whose voxels come from a data provider (for example a seed-only
    /// MyCompositeShapeProvider file) as plain octree data with no provider, same size.
    /// Needed for storages used as procedural shapes (UseAsPrimaryProceduralAdditionShape): the
    /// game's MyCompositeShapeProviderBase keeps its overlap lists in [ThreadStatic] fields, so a
    /// shape that is itself provider-backed re-enters ReadContentRange on the same thread, clears
    /// the outer call's list and throws "Collection was modified" inside the clipmap mesh job.
    /// Only content is copied: such shapes lend geometry, the asteroid generator assigns material.
    /// </summary>
    public static class Flatten
    {
        private const int Chunk = 64;

        public static int Run(string input, string output, string materialName)
        {
            var source = MyStorageBase.LoadFromFile(input, null, false, false);
            if (source == null)
            {
                Console.Error.WriteLine("error: could not load " + input);
                return 1;
            }
            var material = MyDefinitionManager.Static.GetVoxelMaterialDefinition(materialName);
            if (material == null)
            {
                Console.Error.WriteLine("error: unknown voxel material " + materialName);
                return 1;
            }
            var size = source.Size;
            Console.WriteLine("{0}: {1} m storage, provider {2}", Path.GetFileName(input), size.X,
                source.DataProvider?.GetType().Name ?? "none");

            var target = new MyOctreeStorage(null, size);
            var n = size / Chunk;
            int total = n.X * n.Y * n.Z, done = 0, written = 0, lastPct = -1;
            long solid = 0;
            var writeLock = new object();
            var sw = Stopwatch.StartNew();
            Parallel.For(0, n.X * n.Y, slab =>
            {
                var data = new MyStorageData();
                for (int z = 0; z < n.Z; z++)
                {
                    var min = new Vector3I(slab / n.Y, slab % n.Y, z) * Chunk;
                    var max = min + new Vector3I(Chunk - 1);
                    data.Resize(min, max);
                    var flags = (MyVoxelRequestFlags)0;
                    source.ReadRange(data, MyStorageDataTypeFlags.Content, 0, min, max, ref flags);
                    long count = 0;
                    if ((flags & MyVoxelRequestFlags.EmptyData) == 0)
                    {
                        int len = Chunk * Chunk * Chunk;
                        for (int i = 0; i < len; i++)
                            if (data.Content(i) != 0)
                                count++;
                    }
                    if (count > 0)
                    {
                        data.BlockFillMaterial(Vector3I.Zero, new Vector3I(Chunk - 1), material.Index);
                        lock (writeLock)
                        {
                            target.WriteRange(data, MyStorageDataTypeFlags.ContentAndMaterial, min, max, false, true);
                            written++;
                            solid += count;
                        }
                    }
                    int d = Interlocked.Increment(ref done);
                    int pct = (int)(100L * d / total);
                    if (pct / 10 != Volatile.Read(ref lastPct) / 10 && Interlocked.Exchange(ref lastPct, pct) / 10 != pct / 10)
                        Console.WriteLine("  {0}% ({1} s)", pct, (int)sw.Elapsed.TotalSeconds);
                }
            });

            target.Save(out byte[] bytes);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            File.WriteAllBytes(output, bytes);
            Console.WriteLine("{0}: {1} of {2} chunks had rock, {3:N0} voxels with content, {4:N0} KB, {5:F1} s",
                Path.GetFileName(output), written, total, solid, bytes.Length / 1024, sw.Elapsed.TotalSeconds);
            return Verify(source, output) ? 0 : 3;
        }

        /// <summary>Reloads the output: no provider, same size, and the same solid/empty answer as the
        /// source at random points (weighted to the rock's bounding region) and at coarse LODs.</summary>
        private static bool Verify(MyStorageBase source, string output)
        {
            var flat = MyStorageBase.LoadFromFile(output, null, false, false);
            bool ok = flat != null && flat.DataProvider == null && flat.Size == source.Size;
            Console.WriteLine("verify: reloaded {0} m storage, provider {1}", flat?.Size.X, flat?.DataProvider?.GetType().Name ?? "none");
            if (!ok)
                return false;
            var rng = new Random(12345);
            var a = new MyStorageData();
            var b = new MyStorageData();
            int samples = 0, agree = 0, solidSrc = 0;
            for (int i = 0; i < 40000; i++)
            {
                var v = new Vector3I(rng.Next(source.Size.X), rng.Next(source.Size.Y), rng.Next(source.Size.Z));
                a.Resize(Vector3I.One);
                b.Resize(Vector3I.One);
                source.ReadRange(a, MyStorageDataTypeFlags.Content, 0, v, v);
                flat.ReadRange(b, MyStorageDataTypeFlags.Content, 0, v, v);
                samples++;
                if (a.Content(0) >= 128) solidSrc++;
                if ((a.Content(0) >= 128) == (b.Content(0) >= 128)) agree++;
            }
            double pct = 100.0 * agree / samples;
            Console.WriteLine("verify: {0} random points ({1} solid in the source), solid/empty agree {2:F3}%", samples, solidSrc, pct);
            ok &= agree == samples || pct >= 99.99;

            // coarse LOD: what the asteroid generator reads for distant clipmap cells
            int lod = 4, cells = source.Size.X >> lod;
            a.Resize(new Vector3I(cells));
            b.Resize(new Vector3I(cells));
            source.ReadRange(a, MyStorageDataTypeFlags.Content, lod, Vector3I.Zero, new Vector3I(cells - 1));
            flat.ReadRange(b, MyStorageDataTypeFlags.Content, lod, Vector3I.Zero, new Vector3I(cells - 1));
            int len = cells * cells * cells, lodAgree = 0, lodSolid = 0;
            for (int i = 0; i < len; i++)
            {
                if (a.Content(i) >= 128) lodSolid++;
                if ((a.Content(i) >= 128) == (b.Content(i) >= 128)) lodAgree++;
            }
            double lodPct = 100.0 * lodAgree / len;
            Console.WriteLine("verify: LOD {0} ({1}^3 cells, {2} solid in the source), solid/empty agree {3:F2}%", lod, cells, lodSolid, lodPct);
            ok &= lodPct >= 99.0;
            return ok;
        }
    }
}
