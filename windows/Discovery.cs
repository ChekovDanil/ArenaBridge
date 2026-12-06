using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Security;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ArenaBridge
{
    internal sealed class Engine
    {
        public string Id, Version, Root, Editor;
        public override string ToString() { return Version + "  ·  " + Root; }
        public bool SupportsMcp
        {
            get { return File.Exists(Path.Combine(Root, @"Engine\Plugins\Experimental\ModelContextProtocol\ModelContextProtocol.uplugin")); }
        }
    }

    internal sealed class Discovery
    {
        internal static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        internal readonly List<Engine> Engines = new List<Engine>();
        internal readonly List<string> Projects = new List<string>();
        internal readonly List<string> Blenders = new List<string>();
        private readonly CancellationToken cancellation;
        private static readonly HashSet<string> Excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Windows", "$Recycle.Bin", "System Volume Information", "Recovery", "AppData", ".git", "Engine",
            "Content", "Saved", "Intermediate", "Binaries", "DerivedDataCache", "Plugins", "node_modules" };

        private Discovery(CancellationToken cancellation) { this.cancellation = cancellation; }

        internal static Dictionary<string, object> ReadJson(string path)
        {
            try { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path)); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException)
            { return new Dictionary<string, object>(); }
        }

        internal static string Value(Dictionary<string, object> values, string name)
        {
            object value;
            return values != null && values.TryGetValue(name, out value) ? Convert.ToString(value) : "";
        }

        internal static string Association(string path) { return Value(ReadJson(path), "EngineAssociation"); }

        internal Engine Match(string project)
        {
            string association = Association(project);
            foreach (Engine entry in Engines)
            {
                if (association.Length != 0 && (String.Equals(association, entry.Id, StringComparison.OrdinalIgnoreCase) ||
                    entry.Version == association || entry.Version.StartsWith(association + ".", StringComparison.Ordinal)))
                    return entry;
            }
            if (association.Length == 0)
            {
                for (DirectoryInfo folder = new FileInfo(project).Directory; folder != null; folder = folder.Parent)
                {
                    Engine engine = GetEngine(folder.FullName, "");
                    if (engine != null) return engine;
                }
            }
            return null;
        }

        internal static Engine GetEngine(string root, string id)
        {
            if (String.IsNullOrWhiteSpace(root)) return null;
            string editor = Path.Combine(root, @"Engine\Binaries\Win64\UnrealEditor.exe");
            if (!File.Exists(editor)) return null;
            var version = ReadJson(Path.Combine(root, @"Engine\Build\Build.version"));
            string major = Value(version, "MajorVersion"), minor = Value(version, "MinorVersion"), patch = Value(version, "PatchVersion");
            string versionName = major.Length > 0 && minor.Length > 0 ? major + "." + minor + (patch.Length > 0 ? "." + patch : "") : Path.GetFileName(root);
            return new Engine { Id = id, Version = versionName, Root = root, Editor = editor };
        }

        private void AddEngine(string root, string id)
        {
            Engine engine = GetEngine(root, id);
            if (engine == null) return;
            Engine current = Engines.Find(e => String.Equals(e.Root, root, StringComparison.OrdinalIgnoreCase));
            if (current == null) Engines.Add(engine);
            else if (String.IsNullOrEmpty(current.Id) || id.StartsWith("{", StringComparison.Ordinal)) current.Id = id;
        }

        private static string[] Directories(string folder) { try { return Directory.GetDirectories(folder); } catch (IOException) { return new string[0]; } catch (UnauthorizedAccessException) { return new string[0]; } }
        private static string[] Files(string folder, string pattern) { try { return Directory.GetFiles(folder, pattern); } catch (IOException) { return new string[0]; } catch (UnauthorizedAccessException) { return new string[0]; } }

        private void AddProject(string path)
        {
            if (File.Exists(path) && !Projects.Contains(path, StringComparer.OrdinalIgnoreCase)) Projects.Add(path);
        }

        private bool Visit(string folder, int depth, Action<string> action, ref int remaining)
        {
            cancellation.ThrowIfCancellationRequested();
            if (remaining-- <= 0) return false;
            action(folder);
            if (depth == 0) return true;
            foreach (string child in Directories(folder))
            {
                if (Excluded.Contains(Path.GetFileName(child))) continue;
                try { if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { continue; }
                if (!Visit(child, depth - 1, action, ref remaining)) return false;
            }
            return true;
        }

        private static void RegistrySearch(Discovery result)
        {
            try
            {
                using (RegistryKey custom = Registry.CurrentUser.OpenSubKey(@"Software\Epic Games\Unreal Engine\Builds"))
                    if (custom != null) foreach (string id in custom.GetValueNames()) result.AddEngine(custom.GetValue(id) as string, id);
            }
            catch (Exception ex) when (ex is SecurityException || ex is UnauthorizedAccessException) { }
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (RegistryKey hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (RegistryKey installed = hive.OpenSubKey(@"Software\EpicGames\Unreal Engine"))
                    {
                        if (installed == null) continue;
                        foreach (string id in installed.GetSubKeyNames())
                        using (RegistryKey installation = installed.OpenSubKey(id))
                            if (installation != null) result.AddEngine(installation.GetValue("InstalledDirectory") as string, id);
                    }
                }
                catch (Exception ex) when (ex is SecurityException || ex is UnauthorizedAccessException) { }
            }
        }

        private void LauncherSearch()
        {
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            object list;
            if (ReadJson(Path.Combine(data, @"Epic\UnrealEngineLauncher\LauncherInstalled.dat")).TryGetValue("InstallationList", out list) && list is IEnumerable)
                foreach (var item in ((IEnumerable)list).OfType<Dictionary<string, object>>())
                    if (Value(item, "AppName").StartsWith("UE_", StringComparison.OrdinalIgnoreCase))
                        AddEngine(Value(item, "InstallLocation"), Value(item, "AppName").Substring(3));
        }

        private void RecentProjects()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var configs = new List<string> { Path.Combine(local, @"EpicGamesLauncher\Saved\Config\Windows\GameUserSettings.ini") };
            foreach (string version in Directories(Path.Combine(local, "UnrealEngine")))
                foreach (string ini in new[] { @"Saved\Config\WindowsEditor\EditorSettings.ini", @"Saved\Config\Windows\EditorSettings.ini" })
                    configs.Add(Path.Combine(version, ini));
            foreach (string config in configs.Where(File.Exists))
            {
                try
                {
                    foreach (string line in File.ReadLines(config))
                    {
                        int quote = line.IndexOf("ProjectName=\"", StringComparison.OrdinalIgnoreCase);
                        if (quote >= 0)
                        {
                            int start = quote + "ProjectName=\"".Length, end = line.IndexOf('"', start);
                            if (end > start) AddProject(line.Substring(start, end - start).Replace('/', Path.DirectorySeparatorChar));
                        }
                        const string key = "CreatedProjectPaths=";
                        if (line.TrimStart('+').StartsWith(key, StringComparison.OrdinalIgnoreCase))
                        {
                            string folder = line.TrimStart('+').Substring(key.Length).Trim('"');
                            int budget = 220;
                            Visit(folder, 3, dir => { foreach (string file in Files(dir, "*.uproject")) AddProject(file); }, ref budget);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
        }

        internal static Discovery Scan(string extra, CancellationToken cancellation)
        {
            var result = new Discovery(cancellation);
            RegistrySearch(result);
            result.LauncherSearch();
            result.RecentProjects();
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (string path in Directories(Path.Combine(programs, "Epic Games"))) result.AddEngine(path, "");
            foreach (string path in Directories(Path.Combine(programs, "Blender Foundation")).OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase))
                if (File.Exists(Path.Combine(path, "blender.exe"))) result.Blenders.Add(Path.Combine(path, "blender.exe"));
            Action<string> search = path => {
                result.AddEngine(path, "");
                foreach (string file in Files(path, "*.uproject")) result.AddProject(file);
            };
            foreach (string path in new[] { Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos"), extra })
            {
                if (String.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) continue;
                int budget = 1500;
                result.Visit(path, path == extra ? 7 : 4, search, ref budget);
            }
            foreach (DriveInfo drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                string root = drive.RootDirectory.FullName;
                foreach (string file in Files(root, "*.uproject")) result.AddProject(file);
                foreach (string folder in Directories(root))
                {
                    cancellation.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(folder);
                    if (Excluded.Contains(name) || name.StartsWith("$", StringComparison.Ordinal)) continue;
                    int budget = 45;
                    result.Visit(folder, 1, search, ref budget);
                    if (name.IndexOf("project", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("unreal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("epic", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("проект", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        budget = 850;
                        result.Visit(folder, 4, search, ref budget);
                    }
                }
            }
            result.Projects.Sort(StringComparer.OrdinalIgnoreCase);
            result.Engines.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(b.Version, a.Version));
            return result;
        }

        internal static bool IsProjectOpen(string project)
        {
            using (var finder = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE Name='UnrealEditor.exe'"))
            using (var matches = finder.Get())
                foreach (ManagementObject item in matches)
                    using (item)
                    {
                        string command = item["CommandLine"] as string;
                        if (command != null && command.IndexOf(project, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    }
            return false;
        }
    }
}
