using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Sandbox.Definitions;
using VRage.Game;

namespace SEOffline
{
    /// <summary>
    /// The way in for a program that wants the game in its own process (.NET Framework 4.8, x64):
    ///   static int Main(string[] args) => Headless.Run(() => MyProgram.Run(args));     // the body in a method of its own
    /// and in the body: Headless.Use() for the game's definitions, Headless.Use(mods) for them with mods, then GridScene for live
    /// grids. A test host that owns Main calls Headless.Resolve() before anything names a game type.
    /// A process holds one game with one set of mods at a time, and a crash in the game's native code ends the process. Nothing here
    /// locks: call Use, and work with the definitions and grids it loads, from one thread at a time, and close live grids before
    /// calling Use again.
    /// </summary>
    public static class Headless
    {
        static bool s_engine, s_session;                     // what's up for good, each once
        static string s_mods;                                 // the loaded set, or null while none is whole

        /// <summary>The loaded mods' folders.</summary>
        public static IReadOnlyList<string> Mods { get; private set; } = new string[0];

        /// <summary>The installed game's Bin64: SE_BIN64, else found through Steam's libraries, or null.</summary>
        public static string FindBin64()
        {
            string set = Environment.GetEnvironmentVariable("SE_BIN64");
            if (set != null)
                return File.Exists(Path.Combine(set, "Sandbox.Game.dll")) ? set : null;
            const string usual = @"C:\Program Files (x86)\Steam";
            string steam = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string)?.Replace('/', '\\') ?? usual;
            var libraries = new List<string> { steam, usual };
            string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            try
            {
                if (File.Exists(vdf))
                    libraries.AddRange(Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"").Cast<Match>().Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Console.Error.WriteLine("Steam's list of libraries can't be read, so only its own folder is searched: " + e.Message);
            }
            return libraries.Select(l => Path.Combine(l, "steamapps", "common", "SpaceEngineers", "Bin64"))
                .FirstOrDefault(b => File.Exists(Path.Combine(b, "Sandbox.Game.dll")));
        }

        /// <summary>Makes the game's assemblies loadable. False (said on stderr) when the game isn't found.</summary>
        public static bool Resolve(string bin64 = null)
        {
            if (Engine.Bin64 != null)
                return true;
            bin64 = bin64 ?? FindBin64();
            if (bin64 == null || !File.Exists(Path.Combine(bin64, "Sandbox.Game.dll")))
            {
                Console.Error.WriteLine("Space Engineers' Bin64 not found{0} (set SE_BIN64)", bin64 == null ? "" : ": " + bin64);
                return false;
            }
            Engine.ResolveGameAssemblies(Path.GetFullPath(bin64));       // (the host may change its folder later)
            return true;
        }

        /// <summary>Runs a program's body and ends the process with its exit code: the game leaves a foreground thread behind.
        /// 1 for an exception (on stderr), 2 when the game isn't found.</summary>
        public static int Run(Func<int> body, string bin64 = null)
        {
            int code;
            try
            {
                code = Resolve(bin64) ? body() : 2;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("FAILED: " + e);
                code = 1;
            }
            Environment.Exit(code);
            return code;
        }

        /// <summary>A mod's folder from a folder or a Workshop id (the game's Workshop content). DirectoryNotFoundException when no
        /// mod is there.</summary>
        public static string ModFolder(string mod)
        {
            string dir = Path.GetFullPath(mod.All(char.IsDigit) ? Path.Combine(Engine.Bin64, "..", "..", "..", "workshop", "content", "244850", mod) : mod);
            return Directory.Exists(Path.Combine(dir, "Data")) ? dir : throw new DirectoryNotFoundException("no mod at " + dir + " (a mod folder holds a Data folder)");
        }

        /// <summary>
        /// The game up with exactly these mods (folders or Workshop ids), in a live session. Called again with others, the definitions
        /// are unloaded and loaded anew, as between two worlds: definitions and grids kept from before are stale. The first call
        /// decides the session's settings (GridLook.Settings when none are given). True when anything was loaded. When it throws after
        /// the mods' folders were found, no set is loaded, the one before included: load one again, or start a new process, before
        /// asking the game anything.
        /// </summary>
        public static bool Use(IEnumerable<string> mods = null, MyObjectBuilder_SessionSettings settings = null, string logDir = null)
        {
            var folders = (mods ?? new string[0]).Select(ModFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string key = string.Join("|", folders);
            if (key == s_mods)
                return false;
            s_mods = null;                                      // (a load that fails leaves no set: the next call loads again)
            Mods = new string[0];
            if (!s_engine)
            {
                Engine.Start(logDir ?? Path.Combine(Path.GetTempPath(), "SEOffline"), settings ?? GridLook.Settings());
                s_engine = true;
            }
            else
                MyDefinitionManager.Static.UnloadData();
            Engine.LoadDefinitions(folders.Select(d =>
            {
                var c = new MyModContext();
                c.Init(Path.GetFileName(d.TrimEnd('\\', '/')), null, d);
                return c;
            }).ToList());
            if (!s_session)
            {
                Engine.CreateRealSession(settings ?? GridLook.Settings());
                s_session = true;
            }
            else
                Engine.RenewSession();
            s_mods = key;
            Mods = folders.AsReadOnly();
            return true;
        }
    }
}
