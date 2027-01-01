using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Sandbox;
using Sandbox.Definitions;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Gui;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;
using Sandbox.Graphics;
using Sandbox.Graphics.GUI;
using VRage.FileSystem;
using VRage.Game;
using VRage.Game.Definitions;
using VRage.Game.Components.Session;
using VRage.Game.Localization;
using VRage.Input;
using VRage.Utils;
using VRageMath;
using VRageRender;
using VRageRender.Messages;

namespace SEOffline
{
    /// <summary>
    /// ui OUTDIR STEP... [--size WxH] [--character NAME] [--mod DIR|ID]... [--plugin DLL]...: the game's menus and plugins' windows, as
    /// the game tells its renderer to draw them. The windows are live ones in the game's own screen manager, opened as a player
    /// opens them; nothing is known here about any plugin. Steps, in order:
    ///   terminal[:TAB]     the terminal (K), at a tab by its name
    ///   character          the Character screen, as at a medical room's wardrobe
    ///   click:TEXT[#N]     presses the button with this text in the window on top (#2 the second such from the top)
    ///   close              closes the window on top; close:all every one
    ///   shot:NAME          writes what is drawn now to OUTDIR/NAME.json:
    ///     {size: [w, h], windows: [names, the top one last], draw: [
    ///       ["sprite", path, [r, g, b, a], [x, y, w, h] of the texture or null, x, y, w, h, turn (radians, about its middle), mask path or null]
    ///       ["text", font path, [r, g, b, a] the font's own colour or null, [r, g, b, a], x, y, scale, width it is cut at or null, text]
    ///       ["clip", x, y, w, h] | ["unclip"]]}      pixels from the top left; clips nest, the last one counts
    /// The player is a real one of the game's, standing in an empty world with the character asked for. What needs more (a grid,
    /// other players) is empty or missing; the 3D scene behind a window isn't drawn.
    /// </summary>
    public static class UiLook
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        const int Frame = 100;                  // milliseconds: a window has opened after a few
        const int Frames = 12;
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        static Vector2I s_size;
        static int s_time = 1000;

        public static int Run(string outDir, IList<string> steps, Vector2I size, string character)
        {
            Directory.CreateDirectory(outDir);
            Start(size);
            Player(character);
            foreach (string step in steps)
            {
                int at = step.IndexOf(':');
                string what = at < 0 ? step : step.Substring(0, at), of = at < 0 ? null : step.Substring(at + 1);
                try
                {
                    Step(outDir, what, of);
                }
                catch (Exception e)
                {
                    // the steps after it count on it
                    Console.Error.WriteLine("error: step " + step + ": " + (Engine.Trace || !(e is StepException) ? e.ToString() : e.Message));
                    return 1;
                }
            }
            return 0;
        }

        sealed class StepException : Exception
        {
            public StepException(string message)
                : base(message)
            {
            }
        }

        static void Step(string outDir, string what, string of)
        {
            if (string.IsNullOrEmpty(of) && (what == "click" || what == "shot"))
                throw new StepException("it wants a name: " + what + ":...");
            if (of != null && (what == "character" || (what == "close" && of != "all")))
                throw new StepException(what == "close" ? "only close or close:all" : "it takes no name");
            switch (what)
            {
                case "terminal":
                    MyGuiScreenTerminal.Show(VRage.Game.ModAPI.MyTerminalPageEnum.Inventory, MySession.Static.LocalCharacter, null);
                    if (of != null)
                    {
                        var tabs = All(Top()).OfType<MyGuiControlTabControl>().First();
                        var page = tabs.Pages.FirstOrDefault(p => Same(p.Text?.ToString(), of))
                            ?? throw new StepException("no tab " + of + ", only " + string.Join(", ", tabs.Pages.Select(p => p.Text)));
                        tabs.SelectedPage = page.PageKey;
                    }
                    break;
                case "character":
                    MyGuiSandbox.AddScreen(new MyGuiScreenLoadInventory(true));
                    break;
                case "click":
                    Click(of);
                    break;
                case "close":
                    do
                        Top().CloseScreen();
                    while (Pass() && of == "all" && MyScreenManager.Screens.Any());
                    break;
                case "shot":
                    Shot(Path.Combine(outDir, of + ".json"));
                    return;
                default:
                    throw new StepException("no such step");
            }
            Pass();
        }

        /// <summary>What the game does for its menus as it starts, and a renderer that says how large the game's pictures are.</summary>
        static void Start(Vector2I size)
        {
            s_size = size;
            // the game's own empty list of the player's skins
            VRage.MyServiceManager.Instance.AddService((VRage.GameServices.IMyInventoryService)new VRage.GameServices.MyNullInventoryService());
            if (MyInput.Static == null)
                MyInput.Initialize(new MyNullInput());
            MyLanguage.Instance.Init();
            MyGuiSandbox.LoadData(nullGui: false);
            MyScreenManager.UpdateThread = System.Threading.Thread.CurrentThread;
            MyGuiManager.UpdateScreenSize(size, size / 2, false);
            MyGuiManager.InitFonts(MyDefinitionManager.Static.GetDefinitions<MyFontDefinition>());
            // a window's background goes by its shape; the game fills this list in LoadContent, which wants a real window
            var back = MyGuiConstants.TEXTURE_SCREEN_BACKGROUND;
            var field = typeof(MyGuiManager).GetField("m_backgroundScreenTextures", Any);
            var list = (System.Collections.IList)Activator.CreateInstance(field.FieldType);
            list.Add(Activator.CreateInstance(field.FieldType.GetGenericArguments()[0], Any, null, new object[] { back.Texture, (int)back.SizePx.X, (int)back.SizePx.Y }, null));
            field.SetValue(null, list);
            MyGuiManager.MouseCursorPosition = new Vector2(-10, -10);      // on nothing
            // the game gives its session components their definitions (the currency's icon, the factions' terms) from a world's own
            // data, which there is none of here
            foreach (var c in Engine.Components(MySession.Static).Where(c => c.Definition.HasValue))
            {
                var d = MyDefinitionManager.Static.GetDefinition<MySessionComponentDefinition>(c.Definition.Value);
                try
                {
                    if (d != null)
                        c.InitFromDefinition(d);
                }
                catch (Exception e)
                {
                    if (Engine.Trace) Console.Error.WriteLine("component " + c.GetType().Name + ": " + e.Message);
                }
            }
        }

        static void Player(string name)
        {
            var d = name == null ? MyDefinitionManager.Static.Characters.First()
                : MyDefinitionManager.Static.Characters.FirstOrDefault(c => Same(c.Name, name)) ?? MyDefinitionManager.Static.Characters.FirstOrDefault(c => Same(c.Id.SubtypeName, name))
                ?? throw new Exception("no character " + name + " (dump-character --list shows them)");
            ulong id = Sync.MyId;
            Sync.Clients.SetLocalSteamId(id, true, "Player");
            string model = string.IsNullOrEmpty(d.Name) ? d.Id.SubtypeName : d.Name;
            MyIdentity identity = Sync.Players.CreateNewIdentity("Player", model, null, true);
            MyPlayer player = Sync.Players.CreateNewPlayer(identity, new MyPlayer.PlayerId(id), "Player", true, true, true);
            MyCharacter character = MyCharacter.CreateCharacter(MatrixD.Identity, Vector3.Zero, "Player", model, null, null, findNearPos: false, identityId: identity.IdentityId);
            identity.ChangeCharacter(character);
            Sync.Players.SetControlledEntityLocally(player.Id, character);
        }

        /// <summary>Time goes by for the windows, until they have opened.</summary>
        static bool Pass()
        {
            for (int i = 0; i < Frames; i++)
            {
                s_time += Frame;
                MyGuiManager.Update(s_time);
                MyScreenManager.Update(s_time);
            }
            return true;
        }

        static MyGuiScreenBase Top()
        {
            Pass();
            return MyScreenManager.GetScreenWithFocus() ?? throw new StepException("no window is open");
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>A window's visible controls, those in others included.</summary>
        static IEnumerable<MyGuiControlBase> All(IMyGuiControlsParent of)
        {
            foreach (MyGuiControlBase c in of.Controls.GetVisibleControls().ToList())
            {
                if (c is MyGuiControlTabControl tabs)
                {
                    yield return c;
                    foreach (var inner in All(tabs.GetTabSubControl(tabs.SelectedPage)))
                        yield return inner;
                    continue;
                }
                yield return c;
                if (c is IMyGuiControlsParent parent)
                    foreach (var inner in All(parent))
                        yield return inner;
            }
        }

        static void Click(string text)
        {
            int n = 1, at = text.LastIndexOf('#');
            if (at > 0 && int.TryParse(text.Substring(at + 1), out int number))
            {
                n = number;
                text = text.Substring(0, at);
            }
            var buttons = All(Top()).OfType<MyGuiControlButton>().Where(b => !string.IsNullOrEmpty(b.Text)).ToList();
            var like = buttons.Where(b => Same(b.Text, text)).OrderBy(b => b.GetPositionAbsoluteTopLeft().Y).ToList();
            if (like.Count < n)
                throw new StepException("no such button in " + Top().GetFriendlyName() + ", only " + string.Join(", ", buttons.Select(b => b.Text).Distinct()));
            if (!like[n - 1].Enabled)
                throw new StepException("the button is greyed out");
            like[n - 1].PressButton();
        }

        static void Shot(string file)
        {
            Top();
            var draw = new List<string>();
            ListeningRender.Heard = m => Hear(m, draw);
            try { MyScreenManager.Draw(); }
            finally { ListeningRender.Heard = null; }
            string windows = string.Join(", ", MyScreenManager.Screens.Select(s => JsonText.Str(s.GetFriendlyName())));
            File.WriteAllText(file, "{\"size\": [" + s_size.X + ", " + s_size.Y + "], \"windows\": [" + windows + "], \"draw\": [\n" + string.Join(",\n", draw) + "\n]}");
            Console.WriteLine("wrote {0} ({1} draws: {2})", file, draw.Count, windows);
        }

        static void Hear(MyRenderMessageBase message, List<string> draw)
        {
            if (!(message is MySpriteDrawRenderMessage of) || of.TargetTexture != null)     // (an LCD's or a plugin's own picture)
                return;
            switch (message)
            {
                case MyRenderMessageDrawSprite s:
                    Sprite(s.Texture, s.Color, s.SourceRectangle, s.DestinationRectangle, s.Rotation, s.MaskTexture);
                    break;
                case MyRenderMessageDrawSpriteExt s:
                    Sprite(s.Texture, s.Color, s.SourceRectangle, s.DestinationRectangle, (float)Math.Atan2(s.RightVector.Y, s.RightVector.X), s.MaskTexture);
                    break;
                case MyRenderMessageDrawString s:
                    var font = MyDefinitionManager.Static.GetDefinition<MyFontDefinition>(MyStringHash.TryGet(s.FontIndex)) ?? MyDefinitionManager.Static.GetDefinition<MyFontDefinition>("Debug");
                    draw.Add("[\"text\", " + JsonText.Str(font.Resources?.Select(x => x.Path).FirstOrDefault() ?? font.CompatibilityPath) + ", "
                        + (font.ColorMask.HasValue ? Rgba(font.ColorMask.Value) : "null") + ", " + Rgba(s.ColorMask) + ", " + F(s.ScreenCoord.X) + ", " + F(s.ScreenCoord.Y) + ", "
                        + F(s.ScreenScale) + ", " + (float.IsInfinity(s.ScreenMaxWidth) ? "null" : F(s.ScreenMaxWidth)) + ", " + JsonText.Str(s.Text) + "]");
                    break;
                case MyRenderMessageSpriteScissorPush s:
                    var r = s.ScreenRectangle;
                    draw.Add("[\"clip\", " + r.X + ", " + r.Y + ", " + r.Width + ", " + r.Height + "]");
                    break;
                case MyRenderMessageSpriteScissorPop _:
                    draw.Add("[\"unclip\"]");
                    break;
                default:
                    Console.Error.WriteLine("not recorded: " + message.MessageType);
                    break;
            }

            void Sprite(string texture, Color c, Rectangle? from, RectangleF to, float turn, string mask) =>
                draw.Add("[\"sprite\", " + JsonText.Str(texture) + ", " + Rgba(c) + ", "
                    + (from.HasValue ? "[" + from.Value.X + ", " + from.Value.Y + ", " + from.Value.Width + ", " + from.Value.Height + "]" : "null") + ", "
                    + F(to.X) + ", " + F(to.Y) + ", " + F(to.Width) + ", " + F(to.Height) + ", " + F(turn) + ", " + (string.IsNullOrEmpty(mask) ? "null" : JsonText.Str(mask)) + "]");
        }

        /// <summary>A picture's size from its file's header, as the renderer would give it; none for what isn't a DDS file.</summary>
        internal static Vector2 TextureSize(string name)
        {
            if (string.IsNullOrEmpty(name) || !name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                return Vector2.Zero;
            string path = Path.IsPathRooted(name) ? name : Path.Combine(MyFileSystem.ContentPath, name);
            if (!File.Exists(path))
                return Vector2.Zero;
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                if (r.BaseStream.Length < 128 || r.ReadInt32() != 0x20534444 || r.ReadInt32() != 124)     // "DDS ", then its header, which gives its own size first
                    return Vector2.Zero;
                r.BaseStream.Position = 12;             // DDS_HEADER: height, then width
                int h = r.ReadInt32();
                return new Vector2(r.ReadInt32(), h);
            }
        }

        static string F(float f) => Math.Round(f, 4).ToString("R", C);
        static string Rgba(Color c) => "[" + c.R + ", " + c.G + ", " + c.B + ", " + c.A + "]";
    }
}
