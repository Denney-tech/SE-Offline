using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using VRage.Game.Models;
using VRageRender.Import;
using VRageMath;

namespace SEOffline
{
    /// <summary>
    /// dump-seats: every block a character sits in (MyCockpitDefinition: cockpits, control seats, passenger seats,
    /// cryo chambers, beds, desks), as JSON keyed "TypeId/Subtype":
    ///   name, cube_size, model, backpack (BlockDefinition.BackpackEnabled: false hides the character's backpack,
    ///   as MyCharacter.Sit -> EnableBag does), first_person,
    ///   character, camera - the model's "character" and "camera" dummies, normalized (MyCockpit.TryGetDummies;
    ///                        the pilot's world matrix is character x the block's, MyCockpit.PlacePilotInSeat),
    ///                        16 floats row-major, or null when the model has none (then the identity),
    ///   animations         - the definition's fields (default, male, female and the three lists),
    ///   clip               - per character definition (--character, default the two vanilla astronauts): the
    ///                        animation MyCockpit.GetSitAnimation picks for its Gender with seed 0, through the
    ///                        character's AnimationMappings, which MyCharacter.Sit fires as the controller event a
    ///                        dynamic track plays as that animation definition.
    /// </summary>
    public static class SeatDump
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        public static int Run(string outPath, string filter, IList<string> characters)
        {
            if (characters.Count == 0)
                characters = new[] { "Default_Astronaut", "Default_Astronaut_Female" };
            var chars = new List<MyCharacterDefinition>();
            foreach (var name in characters)
            {
                var c = MyDefinitionManager.Static.Characters.FirstOrDefault(d => d.Name == name);
                if (c == null)
                {
                    Console.Error.WriteLine("error: no character definition named " + name);
                    return 1;
                }
                chars.Add(c);
            }
            var sb = new StringBuilder("{\n");
            int n = 0, failed = 0;
            var seats = MyDefinitionManager.Static.GetAllDefinitions().OfType<MyCockpitDefinition>()
                .OrderBy(d => d.Id.TypeId.ToString()).ThenBy(d => d.Id.SubtypeName);
            foreach (var def in seats)
            {
                string key = def.Id.TypeId.ToString().Replace("MyObjectBuilder_", "") + "/" + def.Id.SubtypeName;
                if (filter != null && key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (n++ > 0)
                    sb.Append(",\n");
                sb.Append(Str(key)).Append(": {");
                sb.Append("\"name\": ").Append(Str(def.DisplayNameText ?? ""));
                sb.Append(", \"cube_size\": ").Append(Str(def.CubeSize.ToString()));
                sb.Append(", \"public\": ").Append(def.Public ? "true" : "false");
                sb.Append(", \"model\": ").Append(Str(def.Model ?? ""));
                sb.Append(", \"backpack\": ").Append(def.BackpackEnabled ? "true" : "false");
                sb.Append(", \"first_person\": ").Append(def.EnableFirstPerson ? "true" : "false");
                string character = "null", camera = "null";
                try
                {
                    if (!string.IsNullOrEmpty(def.Model))
                    {
                        var model = MyModels.GetModelOnlyDummies(def.Model);
                        MyModelDummy d;
                        if (model.Dummies.TryGetValue("character", out d))
                            character = M(MatrixD.Normalize(d.Matrix));
                        if (model.Dummies.TryGetValue("camera", out d))
                            camera = M(MatrixD.Normalize(d.Matrix));
                    }
                }
                catch (Exception e)
                {
                    failed++;
                    character = "{\"error\": " + Str(e.GetType().Name + ": " + e.Message) + "}";
                }
                sb.Append(", \"character\": ").Append(character);
                sb.Append(", \"camera\": ").Append(camera);
                var lists = def.CharacterAnimations;
                sb.Append(", \"animations\": {\"default\": ").Append(Str(def.CharacterAnimation ?? ""))
                    .Append(", \"male\": ").Append(Str(def.CharacterAnimationMale ?? ""))
                    .Append(", \"female\": ").Append(Str(def.CharacterAnimationFemale ?? ""))
                    .Append(", \"default_list\": ").Append(List(lists?.DefaultAnimations))
                    .Append(", \"male_list\": ").Append(List(lists?.MaleAnimations))
                    .Append(", \"female_list\": ").Append(List(lists?.FemaleAnimations)).Append("}");
                sb.Append(", \"clip\": {").Append(string.Join(", ", chars.Select(c =>
                    Str(c.Name) + ": " + Str(Clip(def, c) ?? "")))).Append("}");
                sb.Append("}");
            }
            sb.Append("\n}\n");
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine("wrote {0} seats to {1} ({2} models could not be read)", n, outPath, failed);
            return failed > 0 ? 3 : 0;
        }

        /// <summary>The animation the game's cockpit picks for a pilot of this definition (MyCockpit.GetSitAnimation, seed 0,
        /// asked of a bare cockpit and character), as the animation definition the character's controller plays.</summary>
        static string Clip(MyCockpitDefinition def, MyCharacterDefinition pilot)
        {
            var sitter = (MyCharacter)FormatterServices.GetUninitializedObject(typeof(MyCharacter));
            sitter.Gender = pilot.Gender;
            var picked = (string)typeof(MyCockpit).GetMethod("GetSitAnimation", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(BareBlock.Of<MyCockpit>(def), new object[] { sitter, 0 });
            if (string.IsNullOrEmpty(picked))
                return null;
            return pilot.AnimationNameToSubtypeName.TryGetValue(picked, out string mapped) ? mapped : picked;
        }

        static string List(IEnumerable<string> items) =>
            "[" + string.Join(", ", (items ?? Enumerable.Empty<string>()).Select(Str)) + "]";

        static string M(MatrixD m) =>
            "[" + string.Join(", ", new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }.Select(x => x.ToString("R", C))) + "]";

        static string Str(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
