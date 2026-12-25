using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox.Definitions;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ObjectBuilders.AI.Bot;
using VRage.Utils;

namespace SEOffline
{
    /// <summary>
    /// bot-model: can a mod choose a bot's character model by re-initialising its own HumanoidBot definition?
    /// Loads the definitions with the mod, reads the mod's bot SBC with the same ModAPI call a mod script uses
    /// (IMyUtilities.SerializeFromXML), sets a one-entry BotModels, runs MyDefinitionBase.Init again and samples
    /// GetBotModel, the call the game's bot spawn uses to pick the model. Every other field must survive, and
    /// restoring the original list must restore the original choice. Exit 0 ok, 3 a check failed.
    /// </summary>
    public static class BotModelCheck
    {
        public static int Run(string subtype, string sbcPath, List<string> models)
        {
            int failures = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine("  {0}  {1}", ok ? "ok  " : "FAIL", what);
                if (!ok)
                    failures++;
            }

            var id = new MyDefinitionId(typeof(MyObjectBuilder_HumanoidBot), subtype);
            if (!MyDefinitionManager.Static.TryGetBotDefinition(id, out MyBotDefinition bot) || !(bot is MyAgentDefinition agent))
            {
                Console.Error.WriteLine("error: bot definition {0} not loaded", id);
                return 1;
            }

            var humanoids = MyDefinitionManager.Static.Characters.Where(c => c.Skeleton == "Humanoid").Select(c => c.Name).ToList();
            Console.WriteLine("{0}: {1} humanoid characters loaded", id, humanoids.Count);

            string xml = File.ReadAllText(sbcPath);
            var defs = ((VRage.Game.ModAPI.IMyUtilities)MyAPIUtilities.Static).SerializeFromXML<MyObjectBuilder_Definitions>(xml);
            var builder = defs?.Bots?.OfType<MyObjectBuilder_AgentDefinition>().FirstOrDefault(b => b.Id.SubtypeId == subtype);
            Check(builder != null, "ModAPI SerializeFromXML reads the bot definition from " + Path.GetFileName(sbcPath));
            if (builder == null)
                return 3;

            string Fields(MyAgentDefinition a)
            {
                var h = a as MyHumanoidBotDefinition;
                return string.Join("|", a.Id, a.BehaviorType, a.BotBehaviorTree, a.RemoveAfterDeath, a.TargetType, a.UseFactionColor,
                    a.JoinSpawnerFaction, a.AgentHeight, a.AgentRadius, a.CanOpenDoors, a.Public, a.Context?.ModId,
                    h?.ChatMessageSet, h?.AllowRouteFlight, h?.MaxRockets, h?.CanTargetBlocks, h?.InventoryItems?.Count);
            }

            HashSet<string> Sample(MyAgentDefinition a)
            {
                var seen = new HashSet<string>();
                for (int i = 0; i < 400; i++)
                    seen.Add(a.GetBotModel(i / 400f));
                return seen;
            }

            string before = Fields(agent);
            var originalChoice = Sample(agent);
            var originalModels = builder.BotModels;
            Console.WriteLine("  before: models {{{0}}}", string.Join(", ", originalChoice));

            foreach (string model in models)
            {
                Check(humanoids.Contains(model), model + " is a loaded humanoid character");
                builder.BotModels = new[] { new MyObjectBuilder_AgentDefinition.BotModelEntry { Name = model, Weight = 1f } };
                agent.Init(builder, agent.Context);
                var chosen = Sample(agent);
                Check(chosen.Count == 1 && chosen.Contains(model), "after re-Init every sample is " + model + " (got {" + string.Join(", ", chosen) + "})");
                Check(Fields(agent) == before, "every other field is unchanged");
            }

            builder.BotModels = originalModels;
            agent.Init(builder, agent.Context);
            Check(Sample(agent).SetEquals(originalChoice), "restoring BotModels restores the original choice");
            Check(Fields(agent) == before, "restored definition matches the loaded one");
            Check(MyDefinitionManager.Static.TryGetBotDefinition(id, out MyBotDefinition again) && ReferenceEquals(again, bot),
                "the definition manager still hands out the same definition object");
            return failures == 0 ? 0 : 3;
        }
    }
}
