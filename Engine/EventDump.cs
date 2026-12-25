using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Sandbox.Definitions;
using VRage.Game;

namespace SEOffline
{
    /// <summary>
    /// The event controller's events (and the other selection lists built the same way), from the game's loaded
    /// entity component definitions: each has a UniqueSelectionId, which a block's SelectedEvent stores. Written for
    /// the SE generator's automation pass (what an event controller watches).
    ///
    ///   SEOffline dump-events OUT.json [--mod DIR|ID]...
    ///   {"EventControllerBlockComponent": {"9": "EventDoorOpened", ...}, "BasicMissionBlock": {...}, ...}
    /// The ids are per component subtype (the block whose list it is: EventControllerBlockComponent for the event
    /// controller); the name is the definition's TypeId (MyEventDoorOpened: a door opened or closed).
    /// </summary>
    public static class EventDump
    {
        public static int Run(string outPath)
        {
            var bySubtype = new System.Collections.Generic.SortedDictionary<string, System.Collections.Generic.SortedDictionary<long, string>>();
            foreach (MyComponentDefinitionBase d in MyDefinitionManager.Static.GetEntityComponentDefinitions())
            {
                var f = d.GetType().GetField("UniqueSelectionId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (f == null)
                    continue;
                long id = Convert.ToInt64(f.GetValue(d));
                string sub = d.Id.SubtypeName ?? "";
                if (!bySubtype.TryGetValue(sub, out var ids))
                    bySubtype[sub] = ids = new System.Collections.Generic.SortedDictionary<long, string>();
                ids[id] = d.Id.TypeId.ToString().Replace("MyObjectBuilder_", "");
            }
            var sb = new StringBuilder("{");
            int n = 0;
            foreach (var kv in bySubtype)
            {
                sb.Append(n++ > 0 ? ", " : "").Append(JsonText.Str(kv.Key)).Append(": {");
                sb.Append(string.Join(", ", kv.Value.Select(x => JsonText.Str(x.Key.ToString()) + ": " + JsonText.Str(x.Value)))).Append("}");
            }
            sb.Append("}");
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine("wrote {0} selection lists to {1}", n, outPath);
            return 0;
        }
    }
}
