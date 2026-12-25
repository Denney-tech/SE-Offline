using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using Sandbox.Engine.Voxels;
using VRage.Voxels;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    /// Merges voxel maps (rotated or not, seed based or not) into ONE axis-aligned storage with no
    /// data provider. Same algorithm and manifest as the in-game Voxel Baker script mod, so
    /// build_mes_asteroid_base.py can use either.
    /// </summary>
    public class Baker
    {
        private const int Chunk = 64;

        public class Source
        {
            public VoxelMapInfo Info;
            public MyStorageBase Storage;
            public MatrixD World, InvWorld;
            public Vector3D Half;
            public Vector3I Size;
            public BoundingBoxD Aabb;
            public bool Aligned;
            public Vector3I AlignedOffset;
            public Vector3D AxisX, AxisY, AxisZ;
        }

        public readonly List<Source> Sources = new List<Source>();
        public Vector3D Corner;         // world position of target voxel (0,0,0)
        public int Size;
        public MyOctreeStorage Target;

        public void AddSource(VoxelMapInfo info)
        {
            var storage = MyStorageBase.LoadFromFile(info.File, null, false, false);
            if (storage == null)
                throw new InvalidOperationException("could not load " + info.File);
            var world = WorldReader.VoxelWorldMatrix(info, storage.Size);
            var inv = MatrixD.Invert(world);
            var half = new Vector3D(storage.Size) / 2.0;
            var local = new BoundingBoxD(-half, half);
            Sources.Add(new Source
            {
                Info = info,
                Storage = storage,
                World = world,
                InvWorld = inv,
                Half = half,
                Size = storage.Size,
                Aabb = local.TransformFast(ref world),
                AxisX = Vector3D.TransformNormal(Vector3D.UnitX, inv),
                AxisY = Vector3D.TransformNormal(Vector3D.UnitY, inv),
                AxisZ = Vector3D.TransformNormal(Vector3D.UnitZ, inv),
            });
        }

        public void Plan()
        {
            var union = BoundingBoxD.CreateInvalid();
            foreach (var s in Sources)
                union.Include(s.Aabb);
            double extent = Math.Max(union.Size.X, Math.Max(union.Size.Y, union.Size.Z));
            Size = Chunk;
            while (Size < extent + 2)
                Size *= 2;
            // Align the target grid with the largest unrotated source so it is copied voxel for
            // voxel. Loaded voxel maps sit half a voxel off whole metres, so the corner is fractional.
            var anchor = Sources.Where(s => IsIdentity(s.World)).OrderByDescending(s => s.Size.X).FirstOrDefault();
            var frac = anchor == null ? Vector3D.Zero : Frac(anchor.World.Translation - anchor.Half);
            var c = union.Center - new Vector3D(Size / 2.0) - frac;
            Corner = new Vector3D(Math.Round(c.X), Math.Round(c.Y), Math.Round(c.Z)) + frac;

            foreach (var s in Sources)
            {
                var corner = s.World.Translation - s.Half;
                var offset = corner - Corner;
                var rounded = new Vector3I((int)Math.Round(offset.X), (int)Math.Round(offset.Y), (int)Math.Round(offset.Z));
                s.Aligned = IsIdentity(s.World) && (offset - new Vector3D(rounded)).AbsMax() < 1e-3;
                s.AlignedOffset = rounded;
            }
        }

        public Vector3D Center => Corner + new Vector3D(Size / 2.0);

        private static Vector3D Frac(Vector3D v) => v - new Vector3D(Math.Floor(v.X), Math.Floor(v.Y), Math.Floor(v.Z));

        private static bool IsIdentity(MatrixD m) =>
            Vector3D.Distance(m.Forward, Vector3D.Forward) < 1e-4 && Vector3D.Distance(m.Up, Vector3D.Up) < 1e-4;

        public int Bake(Action<int, int> progress)
        {
            Target = new MyOctreeStorage(null, new Vector3I(Size));
            var chunks = new List<Vector3I>();
            int n = Size / Chunk;
            for (int x = 0; x < n; x++)
                for (int y = 0; y < n; y++)
                    for (int z = 0; z < n; z++)
                    {
                        var min = Corner + new Vector3D(x, y, z) * Chunk;
                        var box = new BoundingBoxD(min, min + new Vector3D(Chunk));
                        if (Sources.Any(s => s.Aabb.Intersects(box)))
                            chunks.Add(new Vector3I(x, y, z) * Chunk);
                    }

            var tgt = new MyStorageData();
            var src = new MyStorageData();
            for (int i = 0; i < chunks.Count; i++)
            {
                var chunkMin = chunks[i];
                var chunkMax = chunkMin + new Vector3I(Chunk - 1);
                tgt.Resize(new Vector3I(Chunk));
                tgt.ClearContent(MyVoxelConstants.VOXEL_CONTENT_EMPTY);
                tgt.ClearMaterials(MyVoxelConstants.NULL_MATERIAL);
                bool any = false;
                var worldMin = Corner + new Vector3D(chunkMin);
                var chunkBox = new BoundingBoxD(worldMin, worldMin + new Vector3D(Chunk));
                foreach (var s in Sources)
                {
                    if (!s.Aabb.Intersects(chunkBox))
                        continue;
                    any |= s.Aligned ? CopyAligned(s, tgt, src, chunkMin, chunkMax) : Resample(s, tgt, src, chunkMin);
                }
                if (any)
                    Target.WriteRange(tgt, MyStorageDataTypeFlags.ContentAndMaterial, chunkMin, chunkMax, false, true);
                progress?.Invoke(i + 1, chunks.Count);
            }
            return chunks.Count;
        }

        private static bool CopyAligned(Source s, MyStorageData tgt, MyStorageData src, Vector3I chunkMin, Vector3I chunkMax)
        {
            var smin = Vector3I.Max(chunkMin - s.AlignedOffset, Vector3I.Zero);
            var smax = Vector3I.Min(chunkMax - s.AlignedOffset, s.Size - 1);
            if (smin.X > smax.X || smin.Y > smax.Y || smin.Z > smax.Z)
                return false;
            src.Resize(smin, smax);
            s.Storage.ReadRange(src, MyStorageDataTypeFlags.ContentAndMaterial, 0, smin, smax);
            bool any = false;
            Vector3I p;
            for (p.X = smin.X; p.X <= smax.X; p.X++)
                for (p.Y = smin.Y; p.Y <= smax.Y; p.Y++)
                    for (p.Z = smin.Z; p.Z <= smax.Z; p.Z++)
                    {
                        var sp = p - smin;
                        int si = src.ComputeLinear(ref sp);
                        byte c = src.Content(si);
                        if (c == 0)
                            continue;
                        var tp = p + s.AlignedOffset - chunkMin;
                        int ti = tgt.ComputeLinear(ref tp);
                        if (c > tgt.Content(ti))
                        {
                            tgt.Content(ti, c);
                            tgt.Material(ti, src.Material(si));
                            any = true;
                        }
                    }
            return any;
        }

        /// <summary>Source-local voxel coordinate of target voxel t is l0 + t.x*AxisX + t.y*AxisY + t.z*AxisZ;
        /// voxel v is sampled at local position v (the game's convention). Content is trilinear,
        /// material from the strongest neighbour.</summary>
        private bool Resample(Source s, MyStorageData tgt, MyStorageData src, Vector3I chunkMin)
        {
            var origin = Corner + new Vector3D(chunkMin);
            var l0 = Vector3D.Transform(origin, s.InvWorld) + s.Half;
            var lo = new Vector3D(double.MaxValue);
            var hi = new Vector3D(double.MinValue);
            for (int i = 0; i < 8; i++)
            {
                var c = l0 + s.AxisX * ((i & 1) != 0 ? Chunk : 0) + s.AxisY * ((i & 2) != 0 ? Chunk : 0) + s.AxisZ * ((i & 4) != 0 ? Chunk : 0);
                lo = Vector3D.Min(lo, c);
                hi = Vector3D.Max(hi, c);
            }
            var smin = Vector3I.Max(new Vector3I((int)Math.Floor(lo.X) - 1, (int)Math.Floor(lo.Y) - 1, (int)Math.Floor(lo.Z) - 1), Vector3I.Zero);
            var smax = Vector3I.Min(new Vector3I((int)Math.Ceiling(hi.X) + 1, (int)Math.Ceiling(hi.Y) + 1, (int)Math.Ceiling(hi.Z) + 1), s.Size - 1);
            if (smin.X > smax.X || smin.Y > smax.Y || smin.Z > smax.Z)
                return false;

            src.Resize(smin, smax);
            s.Storage.ReadRange(src, MyStorageDataTypeFlags.ContentAndMaterial, 0, smin, smax);
            var srcSize = smax - smin + 1;
            bool any = false;
            Vector3I t;
            for (t.X = 0; t.X < Chunk; t.X++)
                for (t.Y = 0; t.Y < Chunk; t.Y++)
                {
                    var row = l0 + s.AxisX * t.X + s.AxisY * t.Y;
                    for (t.Z = 0; t.Z < Chunk; t.Z++)
                    {
                        var l = row + s.AxisZ * t.Z;
                        int x0 = (int)Math.Floor(l.X), y0 = (int)Math.Floor(l.Y), z0 = (int)Math.Floor(l.Z);
                        if (x0 < smin.X - 1 || y0 < smin.Y - 1 || z0 < smin.Z - 1 || x0 > smax.X || y0 > smax.Y || z0 > smax.Z)
                            continue;
                        double fx = l.X - x0, fy = l.Y - y0, fz = l.Z - z0;
                        double sum = 0;
                        byte bestContent = 0, bestMaterial = MyVoxelConstants.NULL_MATERIAL;
                        for (int i = 0; i < 8; i++)
                        {
                            int dx = i & 1, dy = (i >> 1) & 1, dz = (i >> 2) & 1;
                            var q = new Vector3I(x0 + dx - smin.X, y0 + dy - smin.Y, z0 + dz - smin.Z);
                            if (q.X < 0 || q.Y < 0 || q.Z < 0 || q.X >= srcSize.X || q.Y >= srcSize.Y || q.Z >= srcSize.Z)
                                continue;
                            int qi = src.ComputeLinear(ref q);
                            byte c = src.Content(qi);
                            if (c == 0)
                                continue;
                            sum += (dx == 1 ? fx : 1 - fx) * (dy == 1 ? fy : 1 - fy) * (dz == 1 ? fz : 1 - fz) * c;
                            if (c > bestContent)
                            {
                                bestContent = c;
                                bestMaterial = src.Material(qi);
                            }
                        }
                        byte content = (byte)Math.Min(255, (int)Math.Round(sum));
                        if (content == 0)
                            continue;
                        int ti = tgt.ComputeLinear(ref t);
                        if (content > tgt.Content(ti))
                        {
                            tgt.Content(ti, content);
                            tgt.Material(ti, bestMaterial);
                            any = true;
                        }
                    }
                }
            return any;
        }

        public byte[] Save()
        {
            Target.Save(out byte[] data);
            return data;
        }

        public string Manifest(string name, int bytes)
        {
            var c = CultureInfo.InvariantCulture;
            var center = Center;
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<BakeManifest>\n");
            sb.Append("  <Name>").Append(SecurityElement.Escape(name)).Append("</Name>\n");
            sb.Append("  <Size>").Append(Size).Append("</Size>\n");
            sb.AppendFormat(c, "  <Corner x=\"{0:R}\" y=\"{1:R}\" z=\"{2:R}\" />\n", Corner.X, Corner.Y, Corner.Z);
            sb.AppendFormat(c, "  <Center x=\"{0:R}\" y=\"{1:R}\" z=\"{2:R}\" />\n", center.X, center.Y, center.Z);
            sb.Append("  <Bytes>").Append(bytes).Append("</Bytes>\n  <BakedBy>SEOffline</BakedBy>\n  <Sources>\n");
            foreach (var s in Sources)
            {
                var t = s.World.Translation;
                sb.AppendFormat(c, "    <Source Name=\"{0}\" Size=\"{1}\" Aligned=\"{2}\" CenterX=\"{3:R}\" CenterY=\"{4:R}\" CenterZ=\"{5:R}\" />\n",
                    SecurityElement.Escape(s.Info.StorageName), s.Size.X, s.Aligned ? "true" : "false", t.X, t.Y, t.Z);
            }
            sb.Append("  </Sources>\n</BakeManifest>\n");
            return sb.ToString();
        }

        // ------------------------------------------------------------------ verification

        /// <summary>Content at a world point, max over the sources (how overlapping maps look in game).</summary>
        public byte SampleSources(Vector3D world, MyStorageData scratch)
        {
            byte best = 0;
            foreach (var s in Sources)
            {
                var l = Vector3D.Transform(world, s.InvWorld) + s.Half;
                var v = new Vector3I((int)Math.Round(l.X), (int)Math.Round(l.Y), (int)Math.Round(l.Z));
                if (v.X < 0 || v.Y < 0 || v.Z < 0 || v.X >= s.Size.X || v.Y >= s.Size.Y || v.Z >= s.Size.Z)
                    continue;
                best = Math.Max(best, Read(s.Storage, v, scratch));
            }
            return best;
        }

        /// <summary>Content at a world point in a baked storage placed with its corner at Corner.</summary>
        public byte SampleBaked(MyStorageBase baked, Vector3D world, MyStorageData scratch)
        {
            var l = world - Corner;
            var v = new Vector3I((int)Math.Round(l.X), (int)Math.Round(l.Y), (int)Math.Round(l.Z));
            if (v.X < 0 || v.Y < 0 || v.Z < 0 || v.X >= Size || v.Y >= Size || v.Z >= Size)
                return 0;
            return Read(baked, v, scratch);
        }

        private static byte Read(MyStorageBase storage, Vector3I v, MyStorageData scratch)
        {
            scratch.Resize(Vector3I.One);
            storage.ReadRange(scratch, MyStorageDataTypeFlags.Content, 0, v, v);
            return scratch.Content(0);
        }

        /// <summary>(content, material) at a world point: from the source with the most content there,
        /// and from the bake.</summary>
        public void SampleBoth(MyStorageBase baked, Vector3D world, MyStorageData scratch,
            out byte srcContent, out byte srcMaterial, out byte bakedContent, out byte bakedMaterial)
        {
            srcContent = 0; srcMaterial = MyVoxelConstants.NULL_MATERIAL;
            foreach (var s in Sources)
            {
                var l = Vector3D.Transform(world, s.InvWorld) + s.Half;
                var v = new Vector3I((int)Math.Round(l.X), (int)Math.Round(l.Y), (int)Math.Round(l.Z));
                if (v.X < 0 || v.Y < 0 || v.Z < 0 || v.X >= s.Size.X || v.Y >= s.Size.Y || v.Z >= s.Size.Z)
                    continue;
                ReadBoth(s.Storage, v, scratch, out byte c, out byte m);
                if (c > srcContent) { srcContent = c; srcMaterial = m; }
            }
            var lb = world - Corner;
            var vb = new Vector3I((int)Math.Round(lb.X), (int)Math.Round(lb.Y), (int)Math.Round(lb.Z));
            bakedContent = 0; bakedMaterial = MyVoxelConstants.NULL_MATERIAL;
            if (vb.X >= 0 && vb.Y >= 0 && vb.Z >= 0 && vb.X < Size && vb.Y < Size && vb.Z < Size)
                ReadBoth(baked, vb, scratch, out bakedContent, out bakedMaterial);
        }

        private static void ReadBoth(MyStorageBase storage, Vector3I v, MyStorageData scratch, out byte content, out byte material)
        {
            scratch.Resize(Vector3I.One);
            storage.ReadRange(scratch, MyStorageDataTypeFlags.ContentAndMaterial, 0, v, v);
            content = scratch.Content(0);
            material = scratch.Material(0);
        }
    }
}
