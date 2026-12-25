using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Sandbox.Definitions;

namespace SEOffline
{
    /// <summary>
    /// The game's solar panels, from its loaded definitions. Written for the SE generator's stats (solar output as
    /// the sun moves).
    ///
    ///   SEOffline dump-solar OUT.json [--mod DIR|ID]...
    ///   {"Type/Subtype": {"max_output" (MW), "orientation" [x, y, z] (the panel's facing, in the block's frame),
    ///                     "two_sided", "offset", "size" [x, y, z], "cube": "Large" | "Small"}}
    /// The game's rule (MySolarGameLogicComponent): output = max_output * the facing's dot with the direction to the
    /// sun (its absolute value for a two-sided panel; nothing behind a one-sided one) * the share of 8 pivots on the
    /// panel with a clear ray toward the sun (blocks of its own grid or anything else shade them) * the weather's
    /// solar multiplier. The pivots: a 4 x 2 grid across the block's Left and Up, at
    /// ((i % 4) - 1.5) * cell * size.x / 4 and ((i / 4) - 0.5) * cell * size.y / 2, moved along the facing by
    /// cell * size.z / 2 * offset (each times the Forward's dot with the facing); the ray starts a quarter cell out.
    /// </summary>
    public static class SolarDump
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        static string F(float v) => v.ToString("R", C);

        public static int Run(string outPath)
        {
            var sb = new StringBuilder("{");
            int n = 0;
            foreach (var d in MyDefinitionManager.Static.GetAllDefinitions().OfType<MySolarPanelDefinition>()
                         .OrderBy(x => x.Id.TypeId.ToString()).ThenBy(x => x.Id.SubtypeName))
            {
                string key = d.Id.TypeId.ToString().Replace("MyObjectBuilder_", "") + "/" + d.Id.SubtypeName;
                sb.Append(n++ > 0 ? ", " : "").Append("\"").Append(key).Append("\": {\"max_output\": ").Append(F(d.MaxPowerOutput))
                  .Append(", \"orientation\": [").Append(F(d.PanelOrientation.X)).Append(", ").Append(F(d.PanelOrientation.Y))
                  .Append(", ").Append(F(d.PanelOrientation.Z)).Append("], \"two_sided\": ").Append(d.IsTwoSided ? "true" : "false")
                  .Append(", \"offset\": ").Append(F(d.PanelOffset))
                  .Append(", \"size\": [").Append(d.Size.X).Append(", ").Append(d.Size.Y).Append(", ").Append(d.Size.Z)
                  .Append("], \"cube\": \"").Append(d.CubeSize).Append("\"}");
            }
            sb.Append("}");
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine("wrote {0} solar panels to {1}", n, outPath);
            return 0;
        }
    }
}
