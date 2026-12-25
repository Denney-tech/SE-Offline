using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Sandbox.Definitions;
using VRage.Game.Definitions;
using Sandbox.Game.Components;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using VRage.Game;
using VRage.Utils;
using VRageMath;
using VRageRender;
using VRageRender.Messages;

namespace SEOffline
{
    /// <summary>
    /// What the game puts on screens (LCDs, cockpit and console displays), heard as it tells the renderer: which texture each
    /// screen's material shows, and for a texture it draws itself, the sprites and strings in it.
    ///   pictures: [{path}                  a texture file of the game's Content (Online, Offline, a picture shown as it is)
    ///            | {empty: true}           black
    ///            | {size: [w, h], aspect: [x, y], background: [r, g, b, a], draw: [
    ///                 ["sprite", path, x, y, half width, half height, right x, right y, [r, g, b, a]]
    ///                 ["text", font, x, y, scale, width, align (0 left, 1 right, 2 centre), [r, g, b, a], text]
    ///                 ["clip", x, y, w, h] | ["unclip"]]}]      the surface is size x aspect, stretched over the texture
    ///   fonts: {font: {path, mask: [r, g, b] or null}}
    /// </summary>
    public class ScreenLook
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        readonly Dictionary<string, Vector2I> m_sizes = new Dictionary<string, Vector2I>();
        readonly Dictionary<string, List<string>> m_drawing = new Dictionary<string, List<string>>();
        readonly Dictionary<string, string> m_drawn = new Dictionary<string, string>();          // texture -> its picture
        readonly Dictionary<(uint, string), string> m_shown = new Dictionary<(uint, string), string>();
        readonly HashSet<(uint, string)> m_hidden = new HashSet<(uint, string)>();
        readonly Dictionary<string, int> m_pictures = new Dictionary<string, int>();
        readonly SortedDictionary<string, string> m_fonts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        readonly SortedSet<string> m_materials = new SortedSet<string>(StringComparer.Ordinal);

        List<string> Drawing(string texture)
        {
            if (!m_drawing.TryGetValue(texture ?? "", out var d))
                m_drawing[texture ?? ""] = d = new List<string>();
            return d;
        }

        public void Hear(MyRenderMessageBase message)
        {
            switch (message)
            {
                case MyRenderMessageCreateGeneratedTexture t:
                    m_sizes[t.TextureName] = new Vector2I(t.Width, t.Height);
                    break;
                case MyRenderMessageDrawSpriteAtlas s when s.TargetTexture != null:
                    Drawing(s.TargetTexture).Add("[\"sprite\", " + Str(s.Texture) + ", " + N(s.Position) + ", " + N(s.HalfSize) + ", " + N(s.RightVector) + ", " + Rgba(s.Color) + "]");
                    break;
                case MyRenderMessageDrawStringAligned s when s.TargetTexture != null:
                    Drawing(s.TargetTexture).Add("[\"text\", " + Str(Font(s.FontIndex)) + ", " + N(s.ScreenCoord) + ", " + F(s.ScreenScale) + ", " + s.TextureWidthInPx
                        + ", " + (int)s.Alignment + ", " + Rgba(s.ColorMask) + ", " + Str(s.Text) + "]");
                    break;
                case MyRenderMessageSpriteScissorPush s when s.TargetTexture != null:
                    var r = s.ScreenRectangle;
                    Drawing(s.TargetTexture).Add("[\"clip\", " + r.X + ", " + r.Y + ", " + r.Width + ", " + r.Height + "]");
                    break;
                case MyRenderMessageSpriteScissorPop s when s.TargetTexture != null:
                    Drawing(s.TargetTexture).Add("[\"unclip\"]");
                    break;
                case MyRenderMessageRenderOffscreenTexture o:
                    m_sizes.TryGetValue(o.OffscreenTexture, out var size);
                    m_drawn[o.OffscreenTexture] = "{\"size\": [" + size.X + ", " + size.Y + "], \"aspect\": [" + N(o.AspectRatio) + "], \"background\": "
                        + Rgba(o.BackgroundColor ?? Color.Black) + ", \"draw\": [" + string.Join(", ", Drawing(o.OffscreenTexture)) + "]}";
                    m_drawing.Remove(o.OffscreenTexture);
                    break;
                case MyRenderMessageChangeMaterialTexture c:
                    foreach (var x in c.Changes ?? new Dictionary<MyStringId, MyTextureChange>())
                        m_shown[(c.RenderObjectID, x.Key.String)] = x.Value.ColorMetalFileName;
                    break;
                case MyRenderMessageUpdateModelProperties p when p.FlagsChange.HasValue && p.MaterialName != MyStringId.NullOrEmpty:
                    if ((p.FlagsChange.Value.Remove & RenderFlags.Visible) != 0)
                        m_hidden.Add((p.ID, p.MaterialName.String));
                    else if ((p.FlagsChange.Value.Add & RenderFlags.Visible) != 0)
                        m_hidden.Remove((p.ID, p.MaterialName.String));
                    break;
            }
        }

        string Font(int index)
        {
            var def = MyDefinitionManager.Static.GetDefinition<MyFontDefinition>(MyStringHash.TryGet(index)) ?? MyDefinitionManager.Static.GetDefinition<MyFontDefinition>("Debug");
            string name = def.Id.SubtypeName;
            if (!m_fonts.ContainsKey(name))
                m_fonts[name] = "{\"path\": " + Str(def.Resources?.Select(x => x.Path).FirstOrDefault() ?? def.CompatibilityPath)
                    + ", \"mask\": " + (def.ColorMask.HasValue ? "[" + def.ColorMask.Value.R + ", " + def.ColorMask.Value.G + ", " + def.ColorMask.Value.B + "]" : "null") + "}";
            return name;
        }

        /// <summary>A block's screens drawn as for someone standing by (the game skips far ones).</summary>
        public static void Update(MyCubeBlock b)
        {
            var panels = new List<MyTextPanelComponent>();
            if (b is MyTextPanel lcd && lcd.PanelComponent != null)
                panels.Add(lcd.PanelComponent);
            else if (b is Sandbox.Game.EntityComponents.IMyMultiTextPanelComponentOwner many && many.MultiTextPanel?.Panels != null)
                panels.AddRange(many.MultiTextPanel.Panels);
            foreach (var p in panels)
                p.UpdateAfterSimulation(b.IsWorking, true);
        }

        /// <summary>{screen material: the picture it shows now} of a block, its hidden areas (an LCD's other quarter turns) left out.</summary>
        public Dictionary<string, int> Shown(MyCubeBlock b)
        {
            if (!(b.Render is MyRenderComponentScreenAreas areas))
                return null;
            var now = new Dictionary<string, int>();
            foreach (object a in (System.Collections.IEnumerable)typeof(MyRenderComponentScreenAreas).GetField("m_screenAreas", Any).GetValue(areas))
            {
                string material = (string)a.GetType().GetField("Material", Any).GetValue(a);
                m_materials.Add(material);
                foreach (uint id in (uint[])(a.GetType().GetField("RenderObjectIDs", Any)?.GetValue(a) ?? a.GetType().GetProperty("RenderObjectIDs", Any).GetValue(a)))
                    if (id != uint.MaxValue && !m_hidden.Contains((id, material)) && m_shown.TryGetValue((id, material), out string path) && path != null)
                        now[material] = Picture(path);
            }
            return now;
        }

        int Picture(string path)
        {
            string p = m_drawn.TryGetValue(path, out string drawn) ? drawn : path == "EMPTY" ? "{\"empty\": true}" : "{\"path\": " + Str(path) + "}";
            if (!m_pictures.TryGetValue(p, out int i))
                m_pictures[p] = i = m_pictures.Count;
            return i;
        }

        public string Json() => "\"pictures\": [" + string.Join(",\n", m_pictures.OrderBy(x => x.Value).Select(x => x.Key)) + "],\n\"fonts\": {"
            + string.Join(", ", m_fonts.Select(x => Str(x.Key) + ": " + x.Value)) + "},\n\"screen_materials\": [" + string.Join(", ", m_materials.Select(Str)) + "]";

        static string F(float f) => Math.Round(f, 4).ToString("R", C);
        static string N(Vector2 v) => F(v.X) + ", " + F(v.Y);
        static string Rgba(Color c) => "[" + c.R + ", " + c.G + ", " + c.B + ", " + c.A + "]";
        static string Str(string s) => GridLook.Str(s);
    }
}
