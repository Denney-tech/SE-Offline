using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Sandbox.Game;
using VRage.Game;
using VRageMath;

namespace SEOffline
{
    public class VoxelMapInfo
    {
        public string StorageName;
        public string File;
        public Vector3D MinCorner;      // saved PositionAndOrientation.Position
        public Vector3 Forward, Up;
    }

    public class GridInfo
    {
        public string Name;
        public bool IsStatic;
        public float GridSize;
        public MatrixD World;
        public List<Vector3I> BlockMins = new List<Vector3I>();
    }

    public class ModRef
    {
        public string Name, FriendlyName;
        public ulong PublishedFileId;
    }

    /// <summary>Reads what the baker needs from a world save with plain XML (no game serializer).</summary>
    public class WorldReader
    {
        private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

        public string Folder;
        public List<VoxelMapInfo> VoxelMaps = new List<VoxelMapInfo>();
        public List<GridInfo> Grids = new List<GridInfo>();
        public List<ModRef> Mods = new List<ModRef>();
        public MyObjectBuilder_SessionSettings Settings = new MyObjectBuilder_SessionSettings();

        public static WorldReader Load(string folder, bool readGrids)
        {
            var w = new WorldReader { Folder = folder };
            w.ReadConfig(Path.Combine(folder, "Sandbox_config.sbc"));
            w.ReadSector(Path.Combine(folder, "SANDBOX_0_0_0_.sbs"), readGrids);
            return w;
        }

        private void ReadConfig(string path)
        {
            if (!System.IO.File.Exists(path))
                path = Path.Combine(Folder, "Sandbox.sbc");
            var doc = XDocument.Load(path);
            var settings = doc.Descendants("Settings").FirstOrDefault();
            if (settings != null)
            {
                // The asteroid generator reads these three from the session settings.
                Settings.DepositsCountCoefficient = F(settings, "DepositsCountCoefficient", Settings.DepositsCountCoefficient);
                Settings.DepositSizeDenominator = F(settings, "DepositSizeDenominator", Settings.DepositSizeDenominator);
                Settings.VoxelGeneratorVersion = (int)F(settings, "VoxelGeneratorVersion", Settings.VoxelGeneratorVersion);
            }
            var mods = doc.Descendants("Mods").FirstOrDefault();
            if (mods != null)
                foreach (var m in mods.Elements("ModItem"))
                    Mods.Add(new ModRef
                    {
                        Name = (string)m.Element("Name"),
                        FriendlyName = (string)m.Attribute("FriendlyName"),
                        PublishedFileId = ulong.TryParse((string)m.Element("PublishedFileId"), out var id) ? id : 0,
                    });
        }

        private static float F(XElement parent, string name, float fallback)
        {
            var e = parent.Element(name);
            return e != null && float.TryParse(e.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        }

        private void ReadSector(string path, bool readGrids)
        {
            var doc = XDocument.Load(path);
            foreach (var e in doc.Descendants("MyObjectBuilder_EntityBase"))
            {
                string type = (string)e.Attribute(Xsi + "type");
                var po = e.Element("PositionAndOrientation");
                if (po == null)
                    continue;
                var pos = V3D(po.Element("Position"));
                var fwd = (Vector3)V3D(po.Element("Forward"));
                var up = (Vector3)V3D(po.Element("Up"));

                if (type == "MyObjectBuilder_VoxelMap")
                {
                    string name = (string)e.Element("StorageName");
                    if (!PlainName(name))
                        throw new InvalidDataException("the save names a voxel file outside its folder: " + name);
                    VoxelMaps.Add(new VoxelMapInfo
                    {
                        StorageName = name,
                        File = Path.Combine(Folder, name + ".vx2"),
                        MinCorner = pos,
                        Forward = fwd,
                        Up = up,
                    });
                }
                else if (type == "MyObjectBuilder_CubeGrid" && readGrids)
                {
                    var g = new GridInfo
                    {
                        Name = (string)e.Element("DisplayName"),
                        IsStatic = (string)e.Element("IsStatic") == "true",
                        GridSize = (string)e.Element("GridSizeEnum") == "Small" ? 0.5f : 2.5f,
                        World = MatrixD.CreateWorld(pos, fwd, up),
                    };
                    foreach (var min in e.Descendants("Min"))
                        g.BlockMins.Add(new Vector3I((int)min.Attribute("x"), (int)min.Attribute("y"), (int)min.Attribute("z")));
                    Grids.Add(g);
                }
            }
        }

        /// <summary>A name that stays in the folder it's looked up in: a save may come from anyone.</summary>
        private static bool PlainName(string name) =>
            !string.IsNullOrEmpty(name) && name != "." && name != ".." && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

        private static Vector3D V3D(XElement e)
        {
            double A(string n) => double.Parse((string)e.Attribute(n), CultureInfo.InvariantCulture);
            return new Vector3D(A("x"), A("y"), A("z"));
        }

        /// <summary>World matrix of a loaded voxel map, exactly as MyVoxelMap.Init(objectBuilder)
        /// builds it: centre = min corner + R*(size/2), plus the half-voxel offset SE applies on load.</summary>
        public static MatrixD VoxelWorldMatrix(VoxelMapInfo v, Vector3I storageSize)
        {
            var orientation = MatrixD.CreateWorld(Vector3D.Zero, v.Forward, v.Up);
            var center = v.MinCorner + Vector3D.TransformNormal(new Vector3D(storageSize) / 2.0, orientation);
            var world = MatrixD.CreateWorld(center, orientation.Forward, orientation.Up);
            if (MyPerGameSettings.OffsetVoxelMapByHalfVoxel)
                world.Translation += 0.5;
            return world;
        }

        /// <summary>Folders for the world's mods: local Mods\name, the Workshop content folder, or an
        /// unzipped legacy item under Steam-Workshop-MCP/runtime/extracted.</summary>
        public IEnumerable<(ModRef mod, string path)> ResolveMods(string bin64)
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers", "Mods");
            string workshop = Path.GetFullPath(Path.Combine(bin64, "..", "..", "..", "workshop", "content", "244850"));
            string extracted = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Projects", "Steam-Workshop-MCP", "runtime", "extracted");
            foreach (var m in Mods)
            {
                var candidates = new List<string>();
                if (m.PublishedFileId != 0)
                {
                    candidates.Add(Path.Combine(workshop, m.PublishedFileId.ToString()));
                    candidates.Add(Path.Combine(extracted, m.PublishedFileId.ToString()));
                }
                if (PlainName(m.Name))
                    candidates.Add(Path.Combine(appData, m.Name));
                string found = candidates.FirstOrDefault(c => Directory.Exists(Path.Combine(c, "Data")));
                yield return (m, found);
            }
        }
    }
}
