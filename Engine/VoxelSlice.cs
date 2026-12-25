using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using Sandbox.Engine.Voxels;
using VRage.Voxels;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    /// A cross-section of a storage as a greyscale PNG: one pixel per voxel, white = rock.
    /// Read through the provider like everything else here, so it shows what the game would
    /// generate, plugins included. The way to look at caves without launching the game.
    /// </summary>
    public static class VoxelSlice
    {
        /// <param name="axis">0, 1 or 2: the axis the slice is perpendicular to.</param>
        /// <param name="at">Position of the slice along that axis, metres.</param>
        /// <param name="region">null for the whole storage, or x, y, z, edge in metres; the slice
        /// covers the region's extent on the other two axes.</param>
        public static void Write(MyStorageBase storage, string path, int lod, int axis, int at, int[] region)
        {
            var span = region == null ? storage.Size : new Vector3I(region[3]);
            var first = region == null ? Vector3I.Zero : new Vector3I(region[0], region[1], region[2]);
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            int width = span[u] >> lod, height = span[v] >> lod;
            var pixels = new byte[width * height];
            const int tile = 64;
            int tilesU = (width + tile - 1) / tile, tilesV = (height + tile - 1) / tile;
            Parallel.For(0, tilesU * tilesV, index =>
            {
                int tu = index % tilesU * tile, tv = index / tilesU * tile;
                int w = Math.Min(tile, width - tu), h = Math.Min(tile, height - tv);
                var min = Vector3I.Zero;
                min[axis] = at >> lod;
                min[u] = (first[u] >> lod) + tu;
                min[v] = (first[v] >> lod) + tv;
                var max = min;
                max[u] += w - 1;
                max[v] += h - 1;
                var data = new MyStorageData(MyStorageDataTypeFlags.Content);
                data.Resize(min, max);
                storage.ReadRange(data, MyStorageDataTypeFlags.Content, lod, min, max);
                var p = Vector3I.Zero;
                for (int j = 0; j < h; j++)
                    for (int i = 0; i < w; i++)
                    {
                        p[u] = i; p[v] = j;
                        pixels[(height - 1 - (tv + j)) * width + tu + i] = data.Content(ref p);
                    }
            });
            WritePng(path, pixels, width, height);
            Console.WriteLine("slice: {0} ({1} x {2} px, {3} m per pixel, axis {4} at {5} m)", path, width, height, 1 << lod, "xyz"[axis], at);
        }

        private static void WritePng(string path, byte[] pixels, int width, int height)
        {
            var raw = new byte[(width + 1) * height];
            for (int y = 0; y < height; y++)
                Buffer.BlockCopy(pixels, y * width, raw, y * (width + 1) + 1, width);
            using (var file = File.Create(path))
            {
                file.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);
                var header = new byte[13];
                BigEndian(header, 0, width);
                BigEndian(header, 4, height);
                header[8] = 8;      // bit depth; colour type 0 = greyscale
                Chunk(file, "IHDR", header);
                using (var zlib = new MemoryStream())
                {
                    zlib.WriteByte(0x78); zlib.WriteByte(0x9C);
                    using (var deflate = new DeflateStream(zlib, CompressionLevel.Optimal, true))
                        deflate.Write(raw, 0, raw.Length);
                    uint a = 1, b = 0;
                    foreach (byte value in raw) { a = (a + value) % 65521; b = (b + a) % 65521; }
                    var adler = new byte[4];
                    BigEndian(adler, 0, (int)((b << 16) | a));
                    zlib.Write(adler, 0, 4);
                    Chunk(file, "IDAT", zlib.ToArray());
                }
                Chunk(file, "IEND", new byte[0]);
            }
        }

        private static void BigEndian(byte[] target, int offset, int value)
        {
            target[offset] = (byte)(value >> 24); target[offset + 1] = (byte)(value >> 16);
            target[offset + 2] = (byte)(value >> 8); target[offset + 3] = (byte)value;
        }

        private static readonly uint[] CrcTable = MakeCrcTable();

        private static uint[] MakeCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        private static void Chunk(Stream stream, string tag, byte[] body)
        {
            var length = new byte[4];
            BigEndian(length, 0, body.Length);
            stream.Write(length, 0, 4);
            var name = System.Text.Encoding.ASCII.GetBytes(tag);
            stream.Write(name, 0, 4);
            stream.Write(body, 0, body.Length);
            uint crc = 0xFFFFFFFFu;
            foreach (byte value in name) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
            foreach (byte value in body) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
            var check = new byte[4];
            BigEndian(check, 0, (int)(crc ^ 0xFFFFFFFFu));
            stream.Write(check, 0, 4);
        }
    }
}
