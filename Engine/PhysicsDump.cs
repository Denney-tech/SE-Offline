using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using VRage.Utils;

namespace SEOffline
{
    /// <summary>
    /// The game's caps and constants on how grids move, from its loaded definitions and code. Written for the SE
    /// generator's stats (speed and turning).
    ///
    ///   SEOffline dump-physics OUT.json [--mod DIR|ID]...
    ///   {"environment": "Default",
    ///    "max_speed": {"large", "small"},              m/s (MyGridPhysics.Large/SmallShipMaxLinearVelocity: the
    ///                                                  environment definition's, capped at 149896220)
    ///    "max_angular": {"large", "small"},            rad/s (MyGridPhysics.GetLarge/SmallShipMaxAngularVelocity:
    ///                                                  the environment definition's, capped at the code's limit)
    ///    "gyro": {"inv_tensor_max_limit",              MyGridGyroSystem: the gyros' torque is divided by
    ///             "max_slowdown",                      max(1, (1 / the largest inertia) * inv_tensor_max_limit)
    ///             "slowdown_torque_large", "slowdown_torque_small"}}   the dampening torque's multiplier
    /// </summary>
    public static class PhysicsDump
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        static string F(float v) => v.ToString("R", C);

        static float Static(Type t, string name)
        {
            const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var f = t.GetField(name, all);
            if (f != null)
                return Convert.ToSingle(f.GetValue(null), C);
            var p = t.GetProperty(name, all);
            if (p != null)
                return Convert.ToSingle(p.GetValue(null), C);
            throw new MissingFieldException(t.FullName, name);
        }

        public static int Run(string outPath)
        {
            var env = MyDefinitionManager.Static.GetDefinition<MyEnvironmentDefinition>(MyStringHash.GetOrCompute("Default"))
                      ?? MyDefinitionManager.Static.GetAllDefinitions().OfType<MyEnvironmentDefinition>().FirstOrDefault();
            if (env == null)
            {
                Console.Error.WriteLine("dump-physics: no environment definition loaded");
                return 1;
            }
            float cap = Static(typeof(MyGridPhysics), "LargeShipMaxAngularVelocityLimit");
            float capSmall = Static(typeof(MyGridPhysics), "SmallShipMaxAngularVelocityLimit");
            const float linearCap = 149896220f;                                   // MyGridPhysics' literal
            var fakes = typeof(Sandbox.Engine.Utils.MyFakes);
            var sb = new StringBuilder("{");
            sb.Append("\"environment\": \"").Append(env.Id.SubtypeName).Append("\", ");
            sb.Append("\"max_speed\": {\"large\": ").Append(F(Math.Max(0f, Math.Min(linearCap, env.LargeShipMaxSpeed))))
              .Append(", \"small\": ").Append(F(Math.Max(0f, Math.Min(linearCap, env.SmallShipMaxSpeed)))).Append("}, ");
            sb.Append("\"max_angular\": {\"large\": ").Append(F(Math.Max(0f, Math.Min(cap, env.LargeShipMaxAngularSpeedInRadians))))
              .Append(", \"small\": ").Append(F(Math.Max(0f, Math.Min(capSmall, env.SmallShipMaxAngularSpeedInRadians)))).Append("}, ");
            sb.Append("\"gyro\": {\"inv_tensor_max_limit\": ").Append(F(Static(typeof(MyGridGyroSystem), "INV_TENSOR_MAX_LIMIT")))
              .Append(", \"max_slowdown\": ").Append(F(Static(typeof(MyGridGyroSystem), "MAX_SLOWDOWN")))
              .Append(", \"slowdown_torque_large\": ").Append(F(Static(fakes, "SLOWDOWN_FACTOR_TORQUE_MULTIPLIER_LARGE_SHIP")))
              .Append(", \"slowdown_torque_small\": ").Append(F(Static(fakes, "SLOWDOWN_FACTOR_TORQUE_MULTIPLIER"))).Append("}}");
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine("wrote {0}", outPath);
            return 0;
        }
    }
}
