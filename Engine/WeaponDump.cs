using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.EntityComponents;
using VRage.Game.Components;
using VRage.Utils;
using VRage.Game;

namespace SEOffline
{
    /// <summary>
    /// The game's weapon blocks and what they fire, from its loaded definitions. Written for the SE generator's stats
    /// (damage per second).
    ///
    ///   SEOffline dump-weapons OUT.json [--mod DIR|ID]...
    ///   {"Type/Subtype": {"weapon", "capacitor": null | {"capacity" (MWh), "recharge_draw" (MW), "charge_multiplier",
    ///      "recharge_s"}, "damage_multiplier", "reload_ms", "inventory" (m3),
    ///      "magazines": [{"magazine": "AmmoMagazine/X", "capacity" (rounds), "volume" (m3), "ammo": "Type/Subtype",
    ///                     "kind": "projectile" | "missile", "rate_per_min", "burst", "damage", "count",
    ///                     "explosion_damage", "explosion_radius", "penetration", "speed", "range"}]}}
    /// The game's rules: a weapon fires every 60000 / rate_per_min ms (MyWeaponDefinition: ShootIntervalInMiliseconds)
    /// and, with burst > 0, pauses reload_ms after each burst of that many shots (MyGunBase, the barrels); a
    /// projectile does damage (ProjectileMassDamage) times damage_multiplier to a block it hits (MyProjectile), count
    /// projectiles a shot, plus its explosion's; a missile explodes for explosion_damage within explosion_radius
    /// (MyMissile); a penetrator (artillery, railgun: penetration, MissileHealthPool) destroys blocks until that much
    /// damage is spent, then explodes at the deepest point.
    /// </summary>
    public static class WeaponDump
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        static string F(float v) => v.ToString("R", C);
        static string S(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        static string Key(MyDefinitionId id) => id.TypeId.ToString().Replace("MyObjectBuilder_", "") + "/" + id.SubtypeName;

        public static int Run(string outPath)
        {
            var dm = MyDefinitionManager.Static;
            var sb = new StringBuilder("{");
            int n = 0;
            foreach (var b in dm.GetAllDefinitions().OfType<MyWeaponBlockDefinition>().OrderBy(d => Key(d.Id)))
            {
                if (!dm.TryGetWeaponDefinition(b.WeaponDefinitionId, out var w) || w == null)
                    continue;
                var mags = new StringBuilder();
                foreach (var magId in w.AmmoMagazinesId ?? new MyDefinitionId[0])
                {
                    MyAmmoMagazineDefinition mag;
                    MyAmmoDefinition ammo;
                    try
                    {
                        mag = dm.GetAmmoMagazineDefinition(magId);
                        ammo = dm.GetAmmoDefinition(mag.AmmoDefinitionId);
                    }
                    catch (Exception)
                    {
                        continue;                                           // a magazine or ammo the game can't find
                    }
                    if (mag == null || ammo == null)
                        continue;
                    var data = w.WeaponAmmoDatas != null && (int)ammo.AmmoType < w.WeaponAmmoDatas.Length
                        ? w.WeaponAmmoDatas[(int)ammo.AmmoType] : null;
                    if (data == null)
                        continue;
                    float damage = 0, count = 1, expDamage = 0, expRadius = 0, pool = 0;
                    string kind = "projectile";
                    if (ammo is MyProjectileAmmoDefinition p)
                    {
                        damage = p.ProjectileMassDamage;
                        count = Math.Max(1, p.ProjectileCount);
                        expDamage = p.ProjectileExplosionDamage;
                        expRadius = p.ProjectileExplosionRadius;
                    }
                    else if (ammo is MyMissileAmmoDefinition m)
                    {
                        kind = "missile";
                        expDamage = m.MissileExplosionDamage;
                        expRadius = m.MissileExplosionRadius;
                        pool = m.MissileHealthPool;                      // a penetrator: damage it spends going through blocks
                    }
                    mags.Append(mags.Length > 0 ? ", " : "")
                        .Append("{\"magazine\": ").Append(S(Key(mag.Id))).Append(", \"capacity\": ").Append(mag.Capacity)
                        .Append(", \"volume\": ").Append(F(mag.Volume))
                        .Append(", \"ammo\": ").Append(S(Key(ammo.Id))).Append(", \"kind\": ").Append(S(kind))
                        .Append(", \"rate_per_min\": ").Append(data.RateOfFire).Append(", \"burst\": ").Append(data.ShotsInBurst)
                        .Append(", \"damage\": ").Append(F(damage)).Append(", \"count\": ").Append(F(count))
                        .Append(", \"explosion_damage\": ").Append(F(expDamage)).Append(", \"explosion_radius\": ").Append(F(expRadius)).Append(", \"penetration\": ").Append(F(pool))
                        .Append(", \"speed\": ").Append(F(ammo.DesiredSpeed)).Append(", \"range\": ").Append(F(ammo.MaxTrajectory))
                        .Append("}");
                }
                // a capacitor (the railguns): charged between shots from the grid's power (MyEntityCapacitorComponent:
                // FullRechargeTimeMs = Capacity * 3600 / (RechargeDraw * ChargeMultiplier) * 1000)
                string capacitor = "null";
                if (dm.TryGetContainerDefinition(b.Id, out var cont) && cont?.DefaultComponents != null)
                    foreach (var dc in cont.DefaultComponents)
                    {
                        if (dc.BuilderType.ToString() != "MyObjectBuilder_EntityCapacitorComponent" || !dc.SubtypeId.HasValue)
                            continue;
                        if (dm.TryGetEntityComponentDefinition(new MyDefinitionId(dc.BuilderType, dc.SubtypeId.Value), out var cdef)
                            && cdef is MyEntityCapacitorComponentDefinition cap && cap.RechargeDraw > 0)
                            capacitor = "{\"capacity\": " + F(cap.Capacity) + ", \"recharge_draw\": " + F(cap.RechargeDraw)
                                + ", \"charge_multiplier\": " + F(cap.ChargeMultiplier) + ", \"recharge_s\": "
                                + F(cap.Capacity * 3600f / (cap.RechargeDraw * (cap.ChargeMultiplier > 0 ? cap.ChargeMultiplier : 1f))) + "}";
                    }
                sb.Append(n++ > 0 ? ", " : "").Append(S(Key(b.Id))).Append(": {\"weapon\": ").Append(S(Key(w.Id)))
                  .Append(", \"capacitor\": ").Append(capacitor)
                  .Append(", \"damage_multiplier\": ").Append(F(w.DamageMultiplier)).Append(", \"reload_ms\": ").Append(w.ReloadTime)
                  .Append(", \"inventory\": ").Append(F(b.InventoryMaxVolume)).Append(", \"magazines\": [").Append(mags).Append("]}");
            }
            sb.Append("}");
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine("wrote {0} weapon blocks to {1}", n, outPath);
            return 0;
        }
    }
}
