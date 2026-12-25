using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using VRage.Plugins;

namespace SEOffline
{
    /// <summary>
    /// Loads Pulsar/game plugins (VRage.Plugins.IPlugin) into the headless engine and calls their
    /// Init with a null game instance, so their Harmony patches apply to the same game code the
    /// commands then run. Pulsar itself cannot host this tool (it launches the real game); this
    /// is the other way round. Only plugins whose Init needs no running game work here.
    /// Dependencies (0Harmony.dll and the like) are resolved from the plugin's own folder.
    /// </summary>
    public static class PluginHost
    {
        private static readonly List<string> Folders = new List<string>();
        private static readonly List<IPlugin> Loaded = new List<IPlugin>();
        private static bool _resolverInstalled;

        public static bool Load(IEnumerable<string> paths)
        {
            foreach (var p in paths)
            {
                string path = Path.GetFullPath(p);
                if (!File.Exists(path))
                {
                    Console.Error.WriteLine("error: no plugin at " + path);
                    return false;
                }
                Folders.Add(Path.GetDirectoryName(path));
                if (!_resolverInstalled)
                {
                    AppDomain.CurrentDomain.AssemblyResolve += Resolve;
                    _resolverInstalled = true;
                }
                try
                {
                    var assembly = Assembly.LoadFrom(path);
                    var types = assembly.GetTypes().Where(t => typeof(IPlugin).IsAssignableFrom(t) && !t.IsAbstract).ToList();
                    if (types.Count == 0)
                    {
                        Console.Error.WriteLine("error: {0} has no IPlugin class", Path.GetFileName(path));
                        return false;
                    }
                    foreach (var type in types)
                    {
                        var plugin = (IPlugin)Activator.CreateInstance(type);
                        plugin.Init(null);
                        Loaded.Add(plugin);
                        Console.WriteLine("plugin {0} ({1}) loaded", type.FullName, Path.GetFileName(path));
                    }
                }
                catch (ReflectionTypeLoadException e)
                {
                    Console.Error.WriteLine("error: could not load plugin {0}: {1}", path, e.LoaderExceptions.FirstOrDefault()?.Message ?? e.Message);
                    return false;
                }
                catch (Exception e)
                {
                    var b = e.GetBaseException();
                    Console.Error.WriteLine("error: could not load plugin {0}: {1}\n{2}", path, b.Message, b.StackTrace);
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// voxel-read --probe "text": hands the loaded storage and the text to every loaded plugin
        /// that has a public static string OfflineProbe(object storage, string args), and prints
        /// what it returns. A plugin's own headless checks live in the plugin; this only calls them.
        /// False when no plugin has one, or one threw.
        /// </summary>
        public static bool Probe(object storage, string text)
        {
            bool any = false, failed = false;
            foreach (var plugin in Loaded)
            {
                var method = plugin.GetType().GetMethod("OfflineProbe", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(object), typeof(string) }, null);
                if (method == null)
                    continue;
                any = true;
                try
                {
                    Console.WriteLine(method.Invoke(null, new[] { storage, text }));
                }
                catch (Exception e)
                {
                    failed = true;
                    Console.Error.WriteLine("error: probe failed in {0}: {1}", plugin.GetType().FullName, e.GetBaseException());
                }
            }
            if (!any)
                Console.Error.WriteLine("error: no loaded plugin has a public static string OfflineProbe(object, string)");
            return any && !failed;
        }

        private static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            string file = new AssemblyName(args.Name).Name + ".dll";
            foreach (var folder in Folders)
            {
                string candidate = Path.Combine(folder, file);
                if (File.Exists(candidate))
                    return Assembly.LoadFrom(candidate);
            }
            return null;
        }
    }
}
