using System;
using System.Collections.Generic;
using Sandbox.Engine.Voxels;
using Sandbox.Engine.Voxels.Planet;
using Sandbox.Game.WorldEnvironment;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    /// Asks a planet storage the surface questions the game asks it outside voxel reads
    /// (voxel-read --surface X Y Z): closest surface point, height above the surface, the
    /// surface parameters plants are scattered from, and the line test. With --plugin this shows
    /// what a plugin's patches do to those answers.
    /// </summary>
    public static class SurfaceProbe
    {
        /// <summary>False when the storage is no planet, or a question failed.</summary>
        public static bool Run(MyStorageBase storage, List<Vector3> points)
        {
            var provider = storage.DataProvider as MyPlanetStorageProvider;
            if (provider == null)
            {
                Console.Error.WriteLine("error: --surface needs a planet storage");
                return false;
            }
            bool ok = true;
            var centre = new Vector3(provider.StorageSize.X * 0.5f);
            foreach (var point in points)
            {
                var local = point - centre;
                var direction = Vector3.Normalize(local);
                Vector3 surface;
                provider.Shape.ProjectToSurface(local, out surface);
                Console.WriteLine("surface probe at ({0:F0}, {1:F0}, {2:F0}), {3:F1} m from the centre:", point.X, point.Y, point.Z, local.Length());
                Console.WriteLine("  closest surface point: radius {0:F1} m", surface.Length());
                foreach (float lift in new[] { 100f, 0f, -20f })
                    Console.WriteLine("  height above surface from {0,4:F0} m {1}: {2:F1} m", Math.Abs(lift), lift >= 0 ? "above the point" : "below the point",
                        provider.Shape.GetDistanceToSurfaceCacheless(local + direction * lift));
                try
                {
                    var box = new BoundingBox(point - 8f, point + 8f);
                    provider.Shape.PrepareCache();
                    provider.Material.PrepareRulesForBox(ref box);
                    MySurfaceParams props;
                    provider.ComputeCombinedMaterialAndSurface(point, true, out props);
                    Console.WriteLine("  scatter query: biome {0}, material {1}{2}", props.Biome, props.Material,
                        props.Biome == byte.MaxValue && props.Material == byte.MaxValue ? "  (no item can be placed)" : "");
                }
                catch (Exception e)
                {
                    ok = false;
                    Console.WriteLine("  scatter query failed: " + e.GetBaseException().Message);
                }
                var line = new LineD(point + direction * 150f, point - direction * 150f);
                double start, end;
                bool hit = provider.Intersect(ref line, out start, out end);
                Console.WriteLine("  line test, 150 m above to 150 m below: {0}, offsets {1:F3} .. {2:F3}", hit ? "may hit" : "miss", start, end);
            }
            return ok;
        }
    }
}
