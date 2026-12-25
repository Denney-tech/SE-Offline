using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Havok;
using Sandbox.Engine.Physics;
using Sandbox.Game.GameSystems;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    /// The game's physics (Havok, through the game's own wrapper) run headless, for what only a simulation answers: a
    /// rover's acceleration and the load its springs carry. Havok starts as MySandboxGame starts it; the world takes
    /// MyPhysics.CreateWorldCInfo's settings; each wheel is the game's own wheel constraint
    /// (HkCustomWheelConstraintData), filled as MyMotorSuspension.FillConstraintData fills it, and driven as
    /// MyMotorSuspension.Accelerate drives it.
    ///
    ///   SEOffline physics-probe              a box dropped on a floor: does Havok run here at all
    ///   SEOffline wheel-bench OUT.json IN.txt
    ///
    /// IN.txt (the SE generator writes it: stats.py), one item a line, metres, kg, the chassis frame (x across, y up,
    /// z forward; the origin at the centre of mass):
    ///   gravity G                       m/s2 (9.81: 1 g)
    ///   maxspeed V                      the grid's top speed (m/s)
    ///   chassis MASS HX HY HZ           its mass and the half extents its inertia is taken from (a box)
    ///   assist FORWARD DOWN             its thrust assist (N): forward push (aft thrusters) and downforce (thrust
    ///                                   holding it to the ground); an "assisted" run drives with both at full,
    ///                                   the push only below maxspeed
    ///   gyro FORCE FACTOR               its gyros' ForceMagnitude summed, and the slowdown factor (MyFakes:
    ///                                   SLOWDOWN_FACTOR_TORQUE_MULTIPLIER_LARGE_SHIP 2, small 5): with no steering,
    ///                                   the gyro system brakes the chassis's turning (MyGridGyroSystem's
    ///                                   SlowdownTorque: -angular velocity / inverse inertia * factor, clamped to the
    ///                                   force * factor)
    ///   wheel X Y Z R W MASS PROPULSION POWER STRENGTH FRICTION HEIGHT MINH MAXH AXLEFRICTION LIMITKMH DRIVE [S]
    ///                                   the suspension's attach point; the wheel's radius, width and mass; the
    ///                                   definition's PropulsionForce, MinHeight, MaxHeight, AxleFriction; the
    ///                                   block's Power, Strength, Friction (0..1), Height, SpeedLimit (km/h),
    ///                                   Propulsion (1 or 0); S: +1 when the suspension's travel axis (its block's
    ///                                   Forward) points up, -1 when it points down (mounted the other way round)
    /// The game's rules, each where it's applied below: the spring's strength is the stored strength squared (the
    /// Strength setter), damping 0.7 (no air shock at rest); the tyre's friction 35 * (tanh(6f - 3) / 2 + 0.5)
    /// (PropagateFriction) against voxel ground's 0.65 (MyVoxelPhysicsBody); restitution 0.5; a driving wheel's push
    /// each frame an angular impulse of PropulsionForce * Power, halved by 10 m/s (Lerp(1, 2, min(10, v) / 10)), none
    /// past its speed limit or the wheel turning faster than limit / radius; the grid's linear damping 0, angular 0.1.
    ///
    /// OUT.json, for the blueprint as set and with its wheel settings at their maximums (power, strength and friction
    /// 1, speed limit 360 km/h):
    ///   {"set": {...}, "max": {...}} each {"sag" (m, the springs' compression at rest), "travel" (m, to the stop),
    ///   "load_kg" (the most the springs hold before one bottoms out, the chassis mass included; null past 1000x),
    ///   "bottomed" (at its own mass), "accel": {"t_to": {"5": s, "10": ...}, "top_m_s", "at_60s_m_s", "tipped"}}
    /// </summary>
    public static class WheelBench
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        const float Dt = 1f / 60f;
        static readonly bool Trace = Environment.GetEnvironmentVariable("BENCH_TRACE") == "1";

        public static void StartHavok()
        {
            if (!HkBaseSystem.IsInitialized)
                HkBaseSystem.Init(16777216, s => { }, false, VRage.MyVRage.Platform.System.CreateSharedCriticalSection(spinLock: false));   // as MySandboxGame
        }

        public static HkWorld World(float gravity)
        {
            // the game's own settings, for a 40 km world on one thread (WHEEL_SOFTNESS: no resting velocity), but for
            // the gravity asked for and no collision callbacks (nothing here listens)
            var c = (HkWorld.CInfo)typeof(MyPhysics).GetMethod("CreateWorldCInfo", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { false, 40000f, float.MaxValue, false, 8 });
            c.Gravity = new Vector3(0, -gravity, 0);
            c.FireCollisionCallbacks = false;
            var w = new HkWorld(ref c);
            w.MarkForWrite();
            return w;
        }

        static HkRigidBody Body(HkWorld w, HkShape shape, Vector3 at, float mass, Vector3 inertiaHalf, bool fixedBody,
                                float friction, float restitution, float angularDamping)
        {
            var info = new HkRigidBodyCinfo();
            info.Shape = shape;
            info.Position = at;
            info.Friction = friction;
            info.Restitution = restitution;
            info.LinearDamping = 0f;                              // MyPerGameSettings.DefaultLinearDamping
            info.AngularDamping = angularDamping;
            if (fixedBody)
                info.MotionType = HkMotionType.Fixed;
            else
            {
                info.MotionType = HkMotionType.Dynamic;
                info.Mass = mass;
                info.CalculateBoxInertiaTensor(inertiaHalf, mass);
            }
            var b = new HkRigidBody(info);
            w.AddRigidBody(b);
            return b;
        }

        public static int Probe()
        {
            StartHavok();
            var w = World(9.81f);
            Body(w, new HkBoxShape(new Vector3(50, 1, 50)), new Vector3(0, -1, 0), 0, Vector3.One, true, 0.8f, 0, 0);
            var box = Body(w, new HkBoxShape(new Vector3(1, 1, 1)), new Vector3(0, 5, 0), 1000, Vector3.One, false, 0.8f, 0, 0.1f);
            for (int i = 0; i <= 180; i++)
            {
                if (i % 30 == 0)
                    Console.WriteLine("t {0,4:F2} s  y {1,6:F3} m  vy {2,7:F3} m/s", i / 60f, box.Position.Y, box.LinearVelocity.Y);
                w.StepSimulation(Dt, false);
            }
            return Math.Abs(box.Position.Y - 1f) < 0.15f ? 0 : 3;
        }

        class Wheel
        {
            public Vector3 At; public float R, W, Mass, Propulsion, Power, Strength, Friction, Height, MinH, MaxH, AxleFriction, LimitKmh, S = 1f;
            public Vector3 Axis => Vector3.Up * S;
            /// <summary>The spring's travel to its stop, pushed toward the chassis.</summary>
            public float Travel => S > 0 ? MaxH - Height : Height - MinH;
            public bool Drive;
            public HkRigidBody Body; public Vector3 Rest; public HkWheelResponseModifierUtil Modifier;
        }

        class Rig
        {
            public float Gravity = 9.81f, MaxSpeed = 100f, Mass, Gyro, GyroFactor = 2f, AssistF, AssistD; public Vector3 Half;
            public List<Wheel> Wheels = new List<Wheel>();
        }

        static Rig Read(string path)
        {
            var rig = new Rig();
            foreach (var raw in File.ReadAllLines(path))
            {
                var p = raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length == 0 || p[0].StartsWith("#"))
                    continue;
                Func<int, float> f = i => float.Parse(p[i], C);
                if (p[0] == "gravity") rig.Gravity = f(1);
                else if (p[0] == "maxspeed") rig.MaxSpeed = f(1);
                else if (p[0] == "chassis") { rig.Mass = f(1); rig.Half = new Vector3(f(2), f(3), f(4)); }
                else if (p[0] == "gyro") { rig.Gyro = f(1); rig.GyroFactor = f(2); }
                else if (p[0] == "assist") { rig.AssistF = f(1); rig.AssistD = f(2); }
                else if (p[0] == "wheel")
                    rig.Wheels.Add(new Wheel { At = new Vector3(f(1), f(2), f(3)), R = f(4), W = f(5), Mass = f(6), Propulsion = f(7),
                        Power = f(8), Strength = f(9), Friction = f(10), Height = f(11), MinH = f(12), MaxH = f(13),
                        AxleFriction = f(14), LimitKmh = f(15), Drive = p[16] == "1", S = p.Length > 17 ? f(17) : 1f });
            }
            return rig;
        }

        /// <summary>The rig in a fresh world, settled on flat voxel-like ground; the chassis's mass times scale.</summary>
        static HkWorld Build(Rig rig, float scale, out HkRigidBody chassis, out float groundY)
        {
            var w = World(rig.Gravity);
            // the ground: the lowest a wheel can hang (its rest point at full extension, minus its radius), with room
            float low = rig.Wheels.Min(x => x.At.Y + x.S * x.Height - x.R);
            groundY = low - 0.02f;
            Body(w, new HkBoxShape(new Vector3(10000, 1, 10000)), new Vector3(0, groundY - 1, 0), 0, Vector3.One, true, 0.65f, 0f, 0f);
            // the chassis: its mass and inertia (a box of its half extents), and a small collision shape at its centre of
            // mass, so it rests on its springs alone (a wheel bottoming out is read off the suspension's travel)
            chassis = Body(w, new HkBoxShape(new Vector3(0.05f)), Vector3.Zero, rig.Mass * scale, rig.Half, false, 0.5f, 0f, 0.1f);
            foreach (var x in rig.Wheels)
            {
                x.Rest = x.At + x.Axis * x.Height;                // FillConstraintData: posA = dummy + forward * height
                var tyre = new HkCylinderShape(new Vector3(-x.W / 2, 0, 0), new Vector3(x.W / 2, 0, 0), x.R);
                float tyreFriction = (float)(35.0 * (Math.Tanh(6 * x.Friction - 3) / 2 + 0.5));   // PropagateFriction
                x.Body = Body(w, tyre, x.Rest, x.Mass, new Vector3(x.W / 2, x.R, x.R), false, tyreFriction, 0.5f, 0.1f);
                x.Body.MaxAngularVelocity = float.MaxValue;
                // MyMotorSuspension.CreateConstraint: the wheel's response modifier, softness and acceleration from
                // MyPhysicsConfig (WheelSoftnessRatio 1, WheelSoftnessVelocity 1/60)
                if (Environment.GetEnvironmentVariable("BENCH_NOMOD") != "1")
                    x.Modifier = HkWheelResponseModifierUtil.Create(x.Body, () => 1f, () => 1f / 60f);
                var data = new HkCustomWheelConstraintData();
                Vector3 pivotA = Vector3.Zero, pivotB = x.Rest, axleA = Vector3.Right, axleB = Vector3.Right,
                        susp = x.Axis, steer = x.Axis;
                data.SetInBodySpaceInternal(ref pivotA, ref pivotB, ref axleA, ref axleB, ref susp, ref steer);
                data.SetSteeringAngle(0f);
                data.SetSuspensionDamping(0.7f);                  // Lerp(0.7, 1, air shock 0)
                data.SetSuspensionStrength(x.Strength * x.Strength);   // the Strength setter stores its square
                data.SuspensionMinLimit = x.MinH - x.Height;
                data.SuspensionMaxLimit = x.MaxH - x.Height;
                data.FrictionEnabled = false;                     // driving, or rolling free
                data.DisableLimits();                             // BreakingConstraintChanged: the wheel turns freely
                data.MaxFrictionTorque = x.AxleFriction;
                var con = new HkConstraint(x.Body, chassis, data);
                w.AddConstraint(con);
                con.Enabled = true;
            }
            return w;
        }

        static float Offset(HkRigidBody chassis, Wheel x)
        {
            // how far the spring is pushed from its rest point toward the chassis (the chassis's frame)
            Matrix m = chassis.GetRigidBodyMatrix();
            Vector3 rest = Vector3.Transform(x.Rest, m);
            return x.S * Vector3.Dot(x.Body.Position - rest, Vector3.TransformNormal(x.Axis, m));
        }

        static Dictionary<string, object> Settle(Rig rig, float scale)
        {
            var w = Build(rig, scale, out var chassis, out _);
            for (int i = 0; i < 240; i++)
                w.StepSimulation(Dt, false);
            var offs = rig.Wheels.Select(x => Offset(chassis, x)).ToArray();
            float travel = rig.Wheels.Min(x => x.Travel);
            bool bottom = rig.Wheels.Select((x, i) => offs[i] >= x.Travel - 0.02f).Any(b => b);
            w.Dispose();
            return new Dictionary<string, object> { { "sag", offs.Average() }, { "sag_max", offs.Max() }, { "travel", travel }, { "bottomed", bottom } };
        }

        static Dictionary<string, object> Accel(Rig rig, bool assisted = false)
        {
            var w = Build(rig, 1f, out var chassis, out _);
            for (int i = 0; i < 120; i++)
                w.StepSimulation(Dt, false);
            var marks = new[] { 5f, 10f, 20f, 30f, 50f, 75f, 100f };
            var tTo = new Dictionary<string, object>();
            float top = 0, at60 = 0;
            bool tipped = false;
            for (int i = 0; i < 60 * 60; i++)
            {
                float speed = chassis.LinearVelocity.Length();
                foreach (var x in rig.Wheels)
                {
                    if (!x.Drive)
                        continue;
                    // a wheel turning forward gets no push once the rover, or its own tread, is past the speed limit
                    float limit = x.LimitKmh / 3.6f;
                    Vector3 axle = Vector3.TransformNormal(Vector3.Right, x.Body.GetRigidBodyMatrix());
                    bool forward = Vector3.Dot(x.Body.AngularVelocity, axle) > 0;
                    if (forward && Math.Max(speed, x.Body.AngularVelocity.Length() * x.R) > limit)
                        continue;
                    float force = x.Propulsion * x.Power / (1f + Math.Min(speed, 10f) / 10f);     // (half from 10 m/s up)
                    x.Body.Activate();                            // the game wakes them (ActivatePhysics)
                    chassis.Activate();
                    x.Body.ApplyAngularImpulse(axle * force);
                }
                Brake(rig, chassis);
                if (assisted)                                     // the thrusters at full: forward (+z) up to the grid's top speed, and down
                {
                    Matrix cm = chassis.GetRigidBodyMatrix();
                    chassis.ApplyLinearImpulse((Vector3.TransformNormal(Vector3.Backward, cm) * (speed < rig.MaxSpeed ? rig.AssistF : 0f)
                                                - Vector3.TransformNormal(Vector3.Up, cm) * rig.AssistD) * Dt);
                }
                w.StepSimulation(Dt, false);
                speed = Math.Min(chassis.LinearVelocity.Length(), rig.MaxSpeed);
                top = Math.Max(top, speed);
                foreach (var mk in marks)
                    if (!tTo.ContainsKey(mk.ToString(C)) && speed >= mk - 1e-3f)
                        tTo[mk.ToString(C)] = (i + 1) * Dt;
                float upright = Vector3.Dot(Vector3.TransformNormal(Vector3.Up, chassis.GetRigidBodyMatrix()), Vector3.Up);
                if (upright < 0.3f)
                    tipped = true;
                if (Trace && i < 80 && i % 4 == 0)
                    Console.Error.WriteLine("f {0,3} v {1,5:F2} vy {2,5:F2} y {3,5:F2} | spins {4} | wheel y {5}", i, speed, chassis.LinearVelocity.Y,
                        chassis.Position.Y, string.Join(",", rig.Wheels.Select(x => Vector3.Dot(x.Body.AngularVelocity,
                        Vector3.TransformNormal(Vector3.Right, x.Body.GetRigidBodyMatrix())).ToString("F1", C))),
                        string.Join(",", rig.Wheels.Select(x => (x.Body.Position.Y - x.R).ToString("F2", C))));
                if (Trace && i % 30 == 0)
                    Console.Error.WriteLine("t {0,5:F2}  v {1,6:F2}  vel {2}  up {3,5:F2}  w {4}  y {5,6:F2}  spin {6,7:F2}  offs {7}",
                        i * Dt, speed, chassis.LinearVelocity, upright, chassis.AngularVelocity, chassis.Position.Y,
                        rig.Wheels.Average(x => Vector3.Dot(x.Body.AngularVelocity, Vector3.TransformNormal(Vector3.Right, x.Body.GetRigidBodyMatrix()))),
                        string.Join(",", rig.Wheels.Select(x => Offset(chassis, x).ToString("F2", C))));
                if (i == 60 * 60 - 1)
                    at60 = speed;
            }
            w.Dispose();
            return new Dictionary<string, object> { { "t_to", tTo }, { "top_m_s", top }, { "at_60s_m_s", at60 }, { "tipped", tipped } };
        }

        /// <summary>MyGridGyroSystem with no steering input: the slowdown torque against the chassis's turning.</summary>
        static void Brake(Rig rig, HkRigidBody chassis)
        {
            if (rig.Gyro <= 0)
                return;
            Matrix pose = chassis.GetRigidBodyMatrix().GetOrientation();
            Matrix perInertia = chassis.InverseInertiaTensor;
            Vector3 torque = Vector3.Zero;
            for (int axis = 0; axis < 3; axis++)
            {
                Vector3 about = axis == 0 ? pose.Right : axis == 1 ? pose.Up : pose.Backward;
                float inverse = axis == 0 ? perInertia.M11 : axis == 1 ? perInertia.M22 : perInertia.M33;
                float wanted = Vector3.Dot(chassis.AngularVelocity, about) / inverse;             // what would stop it in a second
                torque -= about * (MathHelper.Clamp(wanted, -rig.Gyro, rig.Gyro) * rig.GyroFactor * MaxSlowdown);
            }
            chassis.ApplyAngularImpulse(torque * Dt);
        }

        static readonly float MaxSlowdown = (float)typeof(MyGridGyroSystem).GetField("MAX_SLOWDOWN", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);

        static Dictionary<string, object> Run(Rig rig)
        {
            var at = Settle(rig, 1f);
            object load = null;
            if (!(bool)at["bottomed"])
            {
                float lo = 1f, hi = 1f;
                bool bottoms = false;
                while (!bottoms && hi < 1000f)
                {
                    lo = hi;
                    hi = Math.Min(hi * 2f, 1000f);
                    bottoms = (bool)Settle(rig, hi)["bottomed"];
                }
                if (bottoms)
                {
                    for (int k = 0; k < 6; k++)
                    {
                        float mid = (lo + hi) / 2;
                        if ((bool)Settle(rig, mid)["bottomed"]) hi = mid; else lo = mid;
                    }
                    load = rig.Mass * lo + rig.Wheels.Sum(x => x.Mass);
                }
            }
            var o = new Dictionary<string, object>(at) { { "load_kg", load }, { "accel", Accel(rig) } };
            if (rig.AssistF > 0 || rig.AssistD > 0)
                o["assisted"] = Accel(rig, true);
            return o;
        }

        static string Json(object v)
        {
            switch (v)
            {
                case null: return "null";
                case bool b: return b ? "true" : "false";
                case float f: return float.IsNaN(f) || float.IsInfinity(f) ? "null" : f.ToString("R", C);
                case double d: return d.ToString("R", C);
                case Dictionary<string, object> m:
                    return "{" + string.Join(", ", m.Select(kv => "\"" + kv.Key + "\": " + Json(kv.Value))) + "}";
                default: return "\"" + v + "\"";
            }
        }

        public static int Bench(string outPath, string inPath)
        {
            StartHavok();
            var rig = Read(inPath);
            if (rig.Wheels.Count == 0 || rig.Mass <= 0)
            {
                Console.Error.WriteLine("wheel-bench: no wheels or no chassis mass in " + inPath);
                return 1;
            }
            var set = Run(rig);
            foreach (var x in rig.Wheels)                         // the wheel settings at their maximums
            {
                x.Power = 1f; x.Strength = 1f; x.Friction = 1f; x.LimitKmh = 360f;
            }
            var max = Run(rig);
            File.WriteAllText(outPath, Json(new Dictionary<string, object> { { "set", set }, { "max", max } }));
            Console.WriteLine("wrote {0}", outPath);
            return 0;
        }
    }
}
