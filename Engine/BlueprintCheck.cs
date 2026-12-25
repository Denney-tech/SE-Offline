using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Definitions;
using VRage.Game;
using VRage.ObjectBuilders;
using VRage.ObjectBuilders.Private;

namespace SEOffline
{
    /// <summary>
    /// check-bp FILE: loads a blueprint with the game's own deserializer and checks what the game
    /// would trip over: unknown block definitions, duplicate entity ids, mechanical links
    /// (TopBlockId / ParentEntityId), and toolbar or event-controller references to blocks that
    /// do not exist. Prints a summary; exit code 0 when clean, 3 when problems were found.
    /// </summary>
    public static class BlueprintCheck
    {
        /// <summary>
        /// pb2xml IN OUT: reads a binary file (a blueprint's bp.sbcB5, a prefab's .sbcB5, a world save's
        /// SANDBOX_0_0_0_.sbsB5 or Sandbox.sbcB5) with the game's protobuf deserializer and writes it as XML,
        /// the way the game would. The file doesn't say what it holds, so each object builder is tried in turn.
        /// </summary>
        public static int PbToXml(string input, string output)
        {
            input = System.IO.Path.GetFullPath(input);            // (the game's file system takes full paths only)
            output = System.IO.Path.GetFullPath(output);
            MyObjectBuilder_Base ob = TryPb<MyObjectBuilder_Definitions>(input)
                ?? TryPb<MyObjectBuilder_Sector>(input)
                ?? (MyObjectBuilder_Base)TryPb<MyObjectBuilder_Checkpoint>(input);
            if (ob == null)
            {
                Console.Error.WriteLine("could not deserialize " + input + " as definitions, a world sector or a checkpoint");
                return 1;
            }
            if (!MyObjectBuilderSerializerKeen.SerializeXML(output, false, ob))
            {
                Console.Error.WriteLine("could not write " + output);
                return 1;
            }
            Console.WriteLine("wrote " + output + " (" + ob.GetType().Name + ")");
            return 0;
        }

        private static T TryPb<T>(string path) where T : MyObjectBuilder_Base
        {
            try
            {
                return MyObjectBuilderSerializerKeen.DeserializePB(path, out T ob) ? ob : null;
            }
            catch (Exception)
            {
                return null;       // the wrong object builder for this file: the caller tries the next
            }
        }

        public static int Run(string path, bool verbose = false)
        {
            if (!MyObjectBuilderSerializerKeen.DeserializeXML(path, out MyObjectBuilder_Definitions defs) || defs?.ShipBlueprints == null
                || defs.ShipBlueprints.Length == 0)
            {
                Console.Error.WriteLine("could not deserialize a ship blueprint from " + path);
                return 1;
            }
            var problems = new List<string>();
            var bp = defs.ShipBlueprints[0];
            var ids = new Dictionary<long, string>();
            var blocks = new List<MyObjectBuilder_CubeBlock>();
            foreach (var grid in bp.CubeGrids)
            {
                foreach (var b in grid.CubeBlocks)
                {
                    blocks.Add(b);
                    if (!MyDefinitionManager.Static.TryGetCubeBlockDefinition(b.GetId(), out _))
                        problems.Add("unknown block " + b.GetId() + " in grid " + grid.DisplayName);
                    if (b.EntityId != 0)
                    {
                        if (ids.ContainsKey(b.EntityId))
                            problems.Add("duplicate entity id " + b.EntityId);
                        ids[b.EntityId] = b.SubtypeName;
                    }
                }
            }
            int links = 0, refs = 0;
            foreach (var b in blocks)
            {
                if (b is MyObjectBuilder_MechanicalConnectionBlock m && m.TopBlockId.HasValue)
                {
                    links++;
                    if (!ids.ContainsKey(m.TopBlockId.Value))
                        problems.Add(b.SubtypeName + " " + b.EntityId + ": TopBlockId " + m.TopBlockId + " missing");
                }
                if (b is MyObjectBuilder_AttachableTopBlockBase t && t.ParentEntityId != 0 && !ids.ContainsKey(t.ParentEntityId))
                    problems.Add(b.SubtypeName + " " + b.EntityId + ": ParentEntityId missing");
                foreach (var slot in Toolbar(b)?.Slots ?? new List<MyObjectBuilder_Toolbar.Slot>())
                {
                    if (slot.Data is MyObjectBuilder_ToolbarItemTerminalBlock tb)
                    {
                        refs++;
                        if (!ids.ContainsKey(tb.BlockEntityId))
                            problems.Add(b.SubtypeName + " slot " + slot.Index + ": block " + tb.BlockEntityId + " missing");
                    }
                    else if (slot.Data is MyObjectBuilder_ToolbarItemTerminalGroup tg)
                    {
                        refs++;
                        if (!bp.CubeGrids.Any(g => g.BlockGroups != null && g.BlockGroups.Any(x => x.Name == tg.GroupName)))
                            problems.Add(b.SubtypeName + " slot " + slot.Index + ": group '" + tg.GroupName + "' missing");
                    }
                }
                if (b is MyObjectBuilder_TurretControlBlock tcb)
                {
                    foreach (var (what, id) in new[] { ("azimuth rotor", tcb.AzimuthId), ("elevation rotor", tcb.ElevationId), ("camera", tcb.CameraId) })
                    {
                        refs++;
                        if (id == 0 || !ids.ContainsKey(id))
                            problems.Add(b.SubtypeName + ": " + what + " " + id + " missing");
                    }
                    if (verbose)
                        Console.WriteLine("  turret  {0,-28} azimuth {1}, elevation {2}, camera {3}", (b as MyObjectBuilder_TerminalBlock)?.CustomName,
                            ids.TryGetValue(tcb.AzimuthId, out var a1) ? a1 : "?", ids.TryGetValue(tcb.ElevationId, out var a2) ? a2 : "?",
                            ids.TryGetValue(tcb.CameraId, out var a3) ? a3 : "?");
                }
                if (b is MyObjectBuilder_EventControllerBlock ev && ev.SelectedBlocks != null)
                {
                    foreach (long id in ev.SelectedBlocks)
                    {
                        refs++;
                        if (!ids.ContainsKey(id))
                            problems.Add(b.SubtypeName + ": selected block " + id + " missing");
                    }
                }
            }
            // pasting runs every grid through the game's entity-id remap first
            // (MyGridClipboard.ChangeClipboardPreview -> MyEntities.RemapObjectBuilderCollection);
            // a block builder that dereferences a missing field there breaks the paste
            try
            {
                var copies = bp.CubeGrids.Select(g => (VRage.ObjectBuilders.MyObjectBuilder_EntityBase)g.Clone()).ToList();
                Sandbox.Game.Entities.MyEntities.RemapObjectBuilderCollection(copies);
            }
            catch (Exception e)
            {
                problems.Add("paste remap fails: " + e.GetType().Name + ": " + e.Message + " at "
                    + (e.StackTrace ?? "").Split('\n').FirstOrDefault()?.Trim());
                foreach (var grid in bp.CubeGrids)
                {
                    foreach (var b in grid.CubeBlocks)
                    {
                        try { ((MyObjectBuilder_CubeBlock)b.Clone()).Remap(new MyRemapHelperProbe()); }
                        catch (Exception be) { problems.Add("  remap fails on " + b.TypeId + "/" + b.SubtypeName + ": " + be.GetType().Name); }
                    }
                }
            }
            if (verbose)
            {
                foreach (var b in blocks)
                {
                    string name = (b as MyObjectBuilder_TerminalBlock)?.CustomName ?? b.SubtypeName;
                    switch (b)
                    {
                        case MyObjectBuilder_PistonBase p:
                            Console.WriteLine("  piston  {0,-28} velocity {1} limits {2}..{3}", name, p.Velocity, p.MinLimit, p.MaxLimit);
                            break;
                        case MyObjectBuilder_MotorStator s:
                            Console.WriteLine("  rotor   {0,-28} target {1} rad/s, enabled {2}", name, s.TargetVelocity, s.Enabled);
                            break;
                        case MyObjectBuilder_ButtonPanel bpn:
                            Console.WriteLine("  buttons {0,-28} [{1}]: {2}", name,
                                string.Join(", ", (bpn.CustomButtonNames?.Dictionary ?? new Dictionary<int, string>()).Select(kv => kv.Key + "=" + kv.Value)),
                                Actions(bpn.Toolbar, ids));
                            break;
                        case MyObjectBuilder_TextPanel tp:
                            Console.WriteLine("  lcd     {0,-28} {1} '{2}' version {3}", name, tp.ContentType, tp.SelectedScript, tp.Version);
                            break;
                        case MyObjectBuilder_TerminalBlock tb when tb.ComponentContainer?.Components != null
                            && tb.ComponentContainer.Components.Any(c => c.Component is MyObjectBuilder_MultiTextPanelComponent):
                            var mtp = (MyObjectBuilder_MultiTextPanelComponent)tb.ComponentContainer.Components
                                .First(c => c.Component is MyObjectBuilder_MultiTextPanelComponent).Component;
                            Console.WriteLine("  screens {0,-28} {1}", name, string.Join(", ",
                                (mtp.TextPanelsContents ?? new List<VRage.Game.ObjectBuilders.MySerializedTextPanelData>()).Select(t => t.ContentType + " '" + t.SelectedScript + "'")));
                            break;
                        case MyObjectBuilder_RadioAntenna a:
                            Console.WriteLine("  antenna {0,-28} broadcasting {1} radius {2} HUD text '{3}'", name, a.EnableBroadcasting,
                                a.BroadcastRadius > 0 ? a.BroadcastRadius.ToString() : "default (max/10)", a.HudText);
                            break;
                        case MyObjectBuilder_GravityGenerator gg:
                            Console.WriteLine("  gravity {0,-28} {1:0.000} m/s2 field {2} x {3} x {4} m", name, gg.GravityAcceleration,
                                gg.FieldSize.X, gg.FieldSize.Y, gg.FieldSize.Z);
                            break;
                        case MyObjectBuilder_LandingGear g:
                            Console.WriteLine("  gear    {0,-28} autolock {1}", name, g.AutoLock);
                            break;
                        case MyObjectBuilder_TimerBlock t:
                            Console.WriteLine("  timer   {0,-28} delay {1} ms: {2}", name, t.Delay, Actions(t.Toolbar, ids));
                            break;
                        case MyObjectBuilder_EventControllerBlock e:
                            Console.WriteLine("  event   {0,-28} event {1} threshold {2} and {3} lower-or-equal {4} enabled {5} blocks {6}: {7}", name,
                                e.SelectedEvent, e.Threshold, e.ANDGate, e.ConditionInvert, e.Enabled, e.SelectedBlocks?.Count ?? 0, Actions(e.Toolbar, ids));
                            break;
                    }
                }
            }
            Console.WriteLine("{0}: {1} grids, {2} blocks, {3} mechanical links, {4} toolbar/event references, DLC: {5}",
                bp.Id.SubtypeId, bp.CubeGrids.Length, blocks.Count, links, refs, string.Join(", ", bp.DLCs ?? new string[0]));
            foreach (var p in problems)
                Console.Error.WriteLine("  problem: " + p);
            Console.WriteLine(problems.Count == 0 ? "no problems found" : problems.Count + " problems");
            return problems.Count == 0 ? 0 : 3;
        }

        /// <summary>Remap helper that hands every id back unchanged, to find which block fails.</summary>
        sealed class MyRemapHelperProbe : VRage.ModAPI.IMyRemapHelper
        {
            public long RemapEntityId(long oldEntityId) => oldEntityId;
            public string RemapEntityName(long newEntityId) => null;
            public int RemapGroupId(string group, int oldValue) => oldValue;
            public void Clear() { }
            public Dictionary<long, long> GetRemapInfo() => new Dictionary<long, long>();
        }

        static string Actions(MyObjectBuilder_Toolbar toolbar, Dictionary<long, string> ids)
        {
            if (toolbar?.Slots == null)
                return "";
            return string.Join("; ", toolbar.Slots.Select(s =>
            {
                string p = "";
                if (s.Data is MyObjectBuilder_ToolbarItemTerminal term && term.Parameters != null && term.Parameters.Count > 0)
                    p = "(" + string.Join(",", term.Parameters.Select(x => x.Value)) + ")";
                switch (s.Data)
                {
                    case MyObjectBuilder_ToolbarItemTerminalGroup g: return g.GroupName + "." + g._Action + p;
                    case MyObjectBuilder_ToolbarItemTerminalBlock b: return (ids.TryGetValue(b.BlockEntityId, out var n) ? n : "?") + "." + b._Action + p;
                    default: return "?";
                }
            }));
        }

        static MyObjectBuilder_Toolbar Toolbar(MyObjectBuilder_CubeBlock b)
        {
            switch (b)
            {
                case MyObjectBuilder_TimerBlock t: return t.Toolbar;
                case MyObjectBuilder_EventControllerBlock e: return e.Toolbar;
                case MyObjectBuilder_ShipController c: return c.Toolbar;
                case MyObjectBuilder_ButtonPanel p: return p.Toolbar;
                default: return null;
            }
        }
    }
}
