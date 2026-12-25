using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Sandbox.Definitions;
using VRage.Game;

namespace SEOffline
{
    /// <summary>
    /// The game's fuel facts, from its loaded definitions, for fuel use as the game computes it. Written for the SE
    /// generator's stats (fuel endurance).
    ///
    ///   SEOffline dump-fuel OUT.json [--mod DIR|ID]...
    ///   {"gases":      {"Hydrogen": {"energy_density"}},                        GasProperties
    ///    "converters": {"Type/Subtype": {"fuel", "efficiency"}},                 a thruster's FuelConverter: litres a
    ///                   second at full thrust = MaxPowerConsumption / (energy_density * efficiency)
    ///                   (MyEntityThrustComponent.PowerAmountToFuel)
    ///    "producers":  {"Type/Subtype": {"fuel", "max_output", "multiplier", "capacity"}}   a gas-fuelled power
    ///                   producer (the hydrogen engine): litres a second = output (MW) / multiplier
    ///                   (MyGasFueledPowerProducer: CurrentOutput / FuelProductionToCapacityMultiplier a second)
    ///    "reactors":   {"Type/Subtype": {"max_output", "inventory" (m3), "fuels": {"Ingot/Uranium": {"per_second",
    ///                   "mass", "volume"}}}}   items a second at full output (MyReactorDefinition.FuelInfo
    ///                   .ConsumptionPerSecond_Items; MyReactor burns it in proportion to its output); the item's kg
    ///                   and m3 a unit
    ///    "generators": {"Type/Subtype": {"ice_per_second", "gases": {"Hydrogen": ratio}}}   ice to gas: litres a
    ///                   second = ice_per_second * ratio (MyGasGenerator's DefinedOutput)
    ///    "tanks":      {"Type/Subtype": {"gas", "capacity"}}}                    litres
    /// </summary>
    public static class FuelDump
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        static string F(float v) => v.ToString("R", C);
        static string S(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        static string Key(MyDefinitionBase d) => d.Id.TypeId.ToString().Replace("MyObjectBuilder_", "") + "/" + d.Id.SubtypeName;

        static void Section<T>(StringBuilder sb, string name, IEnumerable<T> defs, System.Func<T, string> body)
            where T : MyDefinitionBase
        {
            sb.Append(", ").Append(S(name)).Append(": {");
            int n = 0;
            foreach (var d in defs.OrderBy(Key))
            {
                string b = body(d);
                if (b == null)
                    continue;
                sb.Append(n++ > 0 ? ", " : "").Append(S(Key(d))).Append(": {").Append(b).Append("}");
            }
            sb.Append("}");
            System.Console.WriteLine("  {0}: {1}", name, n);
        }

        public static int Run(string outPath)
        {
            var defs = MyDefinitionManager.Static.GetAllDefinitions().ToList();
            var sb = new StringBuilder("{\"gases\": {");
            int g = 0;
            foreach (var d in defs.OfType<MyGasProperties>().OrderBy(d => d.Id.SubtypeName))
                sb.Append(g++ > 0 ? ", " : "").Append(S(d.Id.SubtypeName))
                  .Append(": {\"energy_density\": ").Append(F(d.EnergyDensity)).Append("}");
            sb.Append("}");
            System.Console.WriteLine("  gases: {0}", g);
            Section(sb, "converters", defs.OfType<MyThrustDefinition>(), t =>
            {
                string fuel = t.FuelConverter?.FuelId.SubtypeName;
                if (string.IsNullOrEmpty(fuel))
                    return null;                                       // an ion or atmospheric thruster: power, no fuel
                return "\"fuel\": " + S(fuel) + ", \"efficiency\": " + F(t.FuelConverter.Efficiency);
            });
            Section(sb, "producers", defs.OfType<MyGasFueledPowerProducerDefinition>(), p =>
                string.IsNullOrEmpty(p.Fuel.FuelId.SubtypeName) ? null
                    : "\"fuel\": " + S(p.Fuel.FuelId.SubtypeName) + ", \"max_output\": " + F(p.MaxPowerOutput)
                      + ", \"multiplier\": " + F(p.FuelProductionToCapacityMultiplier) + ", \"capacity\": " + F(p.FuelCapacity));
            Section(sb, "reactors", defs.OfType<MyReactorDefinition>(), r =>
                r.FuelInfos == null || r.FuelInfos.Length == 0 ? null
                    : "\"max_output\": " + F(r.MaxPowerOutput) + ", \"inventory\": " + F(r.InventoryMaxVolume) + ", \"fuels\": {"
                      + string.Join(", ", r.FuelInfos.Select(x => S(x.FuelId.TypeId.ToString().Replace("MyObjectBuilder_", "") + "/"
                          + x.FuelId.SubtypeName) + ": {\"per_second\": " + F(x.ConsumptionPerSecond_Items)
                          + ", \"mass\": " + F(x.FuelDefinition?.Mass ?? 0) + ", \"volume\": " + F(x.FuelDefinition?.Volume ?? 0) + "}"))
                      + "}");
            Section(sb, "generators", defs.OfType<MyOxygenGeneratorDefinition>(), o =>
                o.ProducedGases == null || o.ProducedGases.Count == 0 ? null
                    : "\"ice_per_second\": " + F(o.IceConsumptionPerSecond) + ", \"gases\": {"
                      + string.Join(", ", o.ProducedGases.Select(x => S(x.Id.SubtypeName) + ": " + F(x.IceToGasRatio))) + "}");
            Section(sb, "tanks", defs.OfType<MyGasTankDefinition>(), t =>
                "\"gas\": " + S(t.StoredGasId.SubtypeName) + ", \"capacity\": " + F(t.Capacity));
            sb.Append("}");
            File.WriteAllText(outPath, sb.ToString());
            System.Console.WriteLine("wrote {0}", outPath);
            return 0;
        }
    }
}
