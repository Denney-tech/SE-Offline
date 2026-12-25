using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Sandbox.Game;
using Steamworks;

namespace SEOffline
{
    /// <summary>
    /// Which of the game's DLCs this computer's Steam user owns, asked as the game asks: each DLC definition's app id
    /// (DLCs.sbc, MyDLCs.DLCs as the definition manager fills it) through Steamworks' ISteamApps.BIsDlcInstalled, the
    /// call MySteamService.IsDlcInstalled makes. Steam is started as app 244850 for the check alone (SteamAPI.Init, as
    /// MySteamService's constructor does, without its RestartAppIfNecessary, which could launch the game) and shut
    /// down after: Steam shows its user playing Space Engineers for a moment. Refused while the game runs, so its own
    /// Steam session is left alone. Written for the SE generator (dlcowned.py).
    ///
    ///   SEOffline dlcs-owned OUT.json
    ///   {"app": 244850, "dlcs": [{"name", "app", "owned"}]}
    /// Exit 3: Steam didn't answer (not running or not signed in); 4: the game is running.
    /// </summary>
    public static class DlcCheck
    {
        public const uint GameAppId = 244850;
        static readonly string[] GameProcesses = { "SpaceEngineers", "Interim" };

        public static bool GameRunning() => GameProcesses.Any(p => Process.GetProcessesByName(p).Length > 0);

        public static int Run(string outPath)
        {
            if (GameRunning())
            {
                Console.Error.WriteLine("Space Engineers is running: the DLC check is left until it's closed");
                return 4;
            }
            var dlcs = MyDLCs.DLCs.Values.OrderBy(d => d.AppId).ToList();
            Environment.SetEnvironmentVariable("SteamAppId", GameAppId.ToString());
            Environment.SetEnvironmentVariable("SteamGameId", GameAppId.ToString());
            bool up;
            try
            {
                up = SteamAPI.Init();
            }
            catch (DllNotFoundException e)
            {
                Console.Error.WriteLine("Steam's library wasn't found (steam_api64.dll in Bin64): " + e.Message);
                return 3;
            }
            if (!up)
            {
                Console.Error.WriteLine("Steam didn't answer (is it running and signed in?)");
                return 3;
            }
            var sb = new StringBuilder();
            try
            {
                sb.Append("{\"app\": ").Append(GameAppId).Append(", \"dlcs\": [");
                for (int i = 0; i < dlcs.Count; i++)
                {
                    var d = dlcs[i];
                    bool owned = SteamApps.BIsDlcInstalled((AppId_t)d.AppId);
                    sb.Append(i > 0 ? ", " : "").Append("{\"name\": \"").Append((d.Name ?? "").Replace("\"", "\\\""))
                      .Append("\", \"app\": ").Append(d.AppId).Append(", \"owned\": ").Append(owned ? "true" : "false").Append("}");
                }
                sb.Append("]}");
            }
            finally
            {
                SteamAPI.Shutdown();
            }
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine("{0} DLCs, {1} owned", dlcs.Count, sb.ToString().Split(new[] { "\"owned\": true" }, StringSplitOptions.None).Length - 1);
            return 0;
        }
    }
}
