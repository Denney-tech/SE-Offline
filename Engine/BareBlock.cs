using System.Runtime.Serialization;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;

namespace SEOffline
{
    /// <summary>A block object that knows its definition and nothing else (no constructor run, no grid): enough to ask the
    /// game's methods that only read the definition.</summary>
    static class BareBlock
    {
        public static T Of<T>(MyCubeBlockDefinition def) where T : MyCubeBlock
        {
            var block = (T)FormatterServices.GetUninitializedObject(typeof(T));
            block.SlimBlock = (MySlimBlock)FormatterServices.GetUninitializedObject(typeof(MySlimBlock));
            block.SlimBlock.BlockDefinition = def;
            return block;
        }
    }
}
