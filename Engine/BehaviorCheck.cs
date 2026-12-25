using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Runtime.Serialization;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.AI;
using Sandbox.Game.AI.BehaviorTree;
using VRage.Game;
using VRage.Game.AI;
using VRage.Utils;

namespace SEOffline
{
    /// <summary>
    /// bt-check: does the game accept a bot behaviour and its trees? Builds the game's own bot factory (with any
    /// --plugin loaded first, so plugin patches that register behaviours apply), reads which behaviour types it
    /// registered, builds the behaviour's ActionCollection the way the game does for a new bot, and runs
    /// MyBehaviorTree.IsCompatibleWithBot on each tree: the named ones, or else every tree a loaded bot definition of
    /// that behaviour type uses. Exit 0 ok, 3 a check failed.
    /// </summary>
    public static class BehaviorCheck
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

        /// <summary>A bot that answers for its actions and nothing else.</summary>
        private sealed class BareBot : RealProxy
        {
            private readonly object m_actions;

            public BareBot(Type actions) : base(typeof(IMyBot)) => m_actions = FormatterServices.GetUninitializedObject(actions);

            public override IMessage Invoke(IMessage message)
            {
                var call = (IMethodCallMessage)message;
                return call.MethodName == "get_BotActions" ? new ReturnMessage(m_actions, null, 0, call.LogicalCallContext, call)
                    : new ReturnMessage(new NotSupportedException("a bare bot has no " + call.MethodName), call);
            }
        }

        public static int Run(string behaviorType, List<string> treeNames)
        {
            int failures = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine("  {0}  {1}", ok ? "ok  " : "FAIL", what);
                if (!ok)
                    failures++;
            }

            var factory = (MyBotFactoryBase)Activator.CreateInstance(MyPerGameSettings.BotFactoryType);
            var byType = (IDictionary)typeof(MyBotFactoryBase).GetField("m_botDataByBehaviorType", Instance).GetValue(factory);
            Console.WriteLine("{0} registers behaviour types: {1}", factory.GetType().Name,
                string.Join(", ", byType.Keys.Cast<string>().OrderBy(k => k)));
            Check(byType.Contains(behaviorType), "behaviour type " + behaviorType + " is registered");
            if (!byType.Contains(behaviorType))
                return 3;

            object data = byType[behaviorType];
            var actionsType = (Type)data.GetType().GetField("BotActionsType").GetValue(data);
            var logicType = (Type)data.GetType().GetField("LogicType").GetValue(data);
            Console.WriteLine("  actions {0} ({1}), logic {2}", actionsType.FullName, actionsType.Assembly.GetName().Name, logicType?.FullName);

            // the game builds the collection, for a bot that has these actions and nothing else
            var actions = ActionCollection.CreateActionCollection((IMyBot)new BareBot(actionsType).GetTransparentProxy());
            var methods = actionsType.GetMethods(Instance);

            var bodies = methods.Select(m => m.GetCustomAttribute<MyBehaviorTreeActionAttribute>())
                .Where(a => a != null && a.ActionType == MyBehaviorTreeActionType.BODY).Select(a => a.ActionName).Distinct().ToList();
            var own = actionsType.GetMethods(Instance | BindingFlags.DeclaredOnly).Select(m => m.GetCustomAttribute<MyBehaviorTreeActionAttribute>())
                .Where(a => a != null && a.ActionType == MyBehaviorTreeActionType.BODY).Select(a => a.ActionName).Distinct().OrderBy(n => n).ToList();
            Console.WriteLine("  {0} actions, {1} declared by {2}: {3}", bodies.Count, own.Count, actionsType.Name, string.Join(", ", own));
            Check(bodies.All(n => actions.ContainsActionDesc(MyStringId.GetOrCompute(n))), "every action is in the collection the game builds");

            var trees = new List<MyBehaviorDefinition>();
            if (treeNames.Count > 0)
            {
                foreach (var name in treeNames)
                {
                    var def = MyDefinitionManager.Static.GetBehaviorDefinitions().FirstOrDefault(d => d.Id.SubtypeName == name);
                    Check(def != null, "behaviour tree " + name + " is loaded");
                    if (def != null)
                        trees.Add(def);
                }
            }
            else
            {
                foreach (var bot in MyDefinitionManager.Static.GetBotDefinitions().Where(b => b.BehaviorType == behaviorType))
                {
                    var def = MyDefinitionManager.Static.GetBehaviorDefinitions().FirstOrDefault(d => d.Id == bot.BotBehaviorTree);
                    Check(def != null, "bot " + bot.Id.SubtypeName + " uses a loaded tree (" + bot.BotBehaviorTree.SubtypeName + ")");
                    if (def != null && !trees.Contains(def))
                        trees.Add(def);
                }

                if (trees.Count == 0)
                    Console.WriteLine("  (no loaded bot definition uses " + behaviorType + "; name trees to check them)");
            }

            var treeDescField = typeof(MyBehaviorTree).GetField("m_treeDesc", Instance);
            foreach (var def in trees)
            {
                var tree = new MyBehaviorTree(def);
                tree.Construct();
                var desc = treeDescField.GetValue(tree);
                var ids = (HashSet<MyStringId>)desc.GetType().GetProperty("ActionIds").GetValue(desc);
                var missing = ids.Where(id => !actions.ContainsActionDesc(id)).Select(id => id.String).OrderBy(s => s).ToList();
                bool ok = tree.IsCompatibleWithBot(actions);
                Check(ok, string.Format("tree {0} ({1} actions) is compatible{2}", def.Id.SubtypeName, ids.Count,
                    missing.Count > 0 ? "; missing: " + string.Join(", ", missing) : ok ? string.Empty : "; parameter counts differ, see the log"));
            }

            return failures == 0 ? 0 : 3;
        }
    }
}
