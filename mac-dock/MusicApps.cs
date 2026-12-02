// The music players on this PC, for Settings > Now Playing: Start menu and Store apps, web apps, shortcuts on the
// desktop, App Paths, programs registered for .mp3, and anything the dock has heard playing.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace MacDock
{
    static class MusicApps
    {
        // Value: what @music-app stores (an AppsFolder id, else a .lnk or .exe path). Icon: what the shell draws it from.
        public sealed class App { public string Name, Value, Icon; }

        static readonly string[] Names = { "music", "ytm", "youtube", "spotify", "saavn", "gaana", "deezer", "tidal", "soundcloud", "media player", "vlc", "foobar", "aimp", "itunes", "winamp", "pandora", "wynk", "mediamonkey", "groove" };
        static readonly string[] Sites = { "music.youtube.com", "youtube.com", "open.spotify.com", "music.apple.com", "music.amazon.", "jiosaavn.com", "gaana.com", "soundcloud.com", "deezer.com", "tidal.com", "pandora.com", "wynk.in" };
        static readonly string[] Exes = { "vlc", "foobar2000", "aimp", "musicbee", "itunes", "applemusic", "spotify", "winamp", "mediamonkey", "ytm-rs" };
        static readonly string[] NotPlayers = { "uninstall", "editor", "recorder", "configuration", "converter", "installer" };
        static readonly string HistoryFile = Path.Combine(AppPaths.DataDir, "musicplayers.txt");

        static bool Has(string text, string[] words) { return text != null && words.Any(w => text.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0); }

        // A player the dock has just heard; browsers are left out (their web apps are found by their shortcuts).
        public static void Heard(string value)
        {
            try
            {
                if (File.Exists(HistoryFile) && File.ReadAllLines(HistoryFile).Contains(value, StringComparer.OrdinalIgnoreCase)) return;
                Directory.CreateDirectory(AppPaths.DataDir);
                File.AppendAllText(HistoryFile, value + "\r\n");
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        public static string NameOfExe(string exe)
        {
            try
            {
                string name = (FileVersionInfo.GetVersionInfo(exe).ProductName ?? "").Trim();
                if (name.Length == 0) name = Path.GetFileNameWithoutExtension(exe);
                return char.ToUpper(name[0]) + name.Substring(1);
            }
            catch { return Path.GetFileNameWithoutExtension(exe); }
        }

        public static bool Shortcut(string lnk, out string target, out string args)
        {
            target = args = "";
            try
            {
                Type type = Type.GetTypeFromProgID("WScript.Shell");
                object link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, Activator.CreateInstance(type), new object[] { lnk });
                target = (string)link.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, link, null) ?? "";
                args = (string)link.GetType().InvokeMember("Arguments", System.Reflection.BindingFlags.GetProperty, null, link, null) ?? "";
                return File.Exists(target);
            }
            catch { return false; }
        }

        static List<App> cache; static string cachedFor; static readonly object scanning = new object();

        public static List<App> Cached(string chosen) { lock (scanning) return cache; }

        // Scans (once per choice) on the calling thread, then reports done. Idempotent while a scan is running.
        static bool scanRunning;
        public static void Warm(string chosen, Action done = null)
        {
            lock (scanning) { if (cache != null) { if (done != null) done(); return; } if (scanRunning) return; scanRunning = true; }
            var t = new System.Threading.Thread(() =>
            {
                List<App> found = null;
                try { found = Find(chosen); } catch (Exception ex) { Program.Log(ex); }
                lock (scanning) { if (found != null) { cache = found; cachedFor = chosen ?? ""; } scanRunning = false; }
                if (found != null && done != null) done();
            }) { IsBackground = true, Name = "music-apps" };
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
        }

        // Sorted by name, one entry per name; "chosen" is always listed.
        public static List<App> Find(string chosen)
        {
            var found = new Dictionary<string, App>(StringComparer.OrdinalIgnoreCase);
            Action<string, string, string> add = (name, value, icon) =>
            {
                if (value == chosen && found.Values.All(a => a.Value != chosen)) found[name] = new App { Name = name, Value = value, Icon = icon };
                else if (!found.ContainsKey(name) && !Has(name, NotPlayers)) found[name] = new App { Name = name, Value = value, Icon = icon };
            };

            AppDirectory.Build();
            HashSet<string> mp3 = Mp3Apps();
            List<KeyValuePair<string, string>> listed;
            lock (AppDirectory.Names) listed = AppDirectory.Apps.ToList();
            foreach (var a in listed)
            {
                bool link = a.Value.Contains("://") || Directory.Exists(a.Value); // web links and folders in the Start menu
                if (a.Value == chosen || (!link && !a.Key.StartsWith("http") && (Has(a.Key, Names) || mp3.Contains(a.Key.Replace(" ", "")))))
                    add(a.Key, a.Value, ShellIcons.AppsFolderPrefix + a.Value);
            }

            foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
                try
                {
                    string dir = Environment.GetFolderPath(folder);
                    var where = folder == Environment.SpecialFolder.Programs || folder == Environment.SpecialFolder.CommonPrograms ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                    foreach (string lnk in Directory.GetFiles(dir, "*.lnk", where))
                    {
                        string target, args, name = Path.GetFileNameWithoutExtension(lnk);
                        if (!Shortcut(lnk, out target, out args) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                        bool site = args.Contains("--app=") && Has(args, Sites);
                        if (lnk == chosen || site || Has(name, Names) || Exes.Contains(Path.GetFileNameWithoutExtension(target), StringComparer.OrdinalIgnoreCase)) add(name, lnk, lnk);
                    }
                }
                catch (Exception ex) { Program.Log(ex); }

            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                foreach (string exe in Exes)
                    try
                    {
                        using (var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exe + ".exe"))
                        {
                            string path = key == null ? null : ((key.GetValue(null) as string) ?? "").Trim('"');
                            if (!string.IsNullOrEmpty(path) && File.Exists(path)) add(NameOfExe(path), path, path);
                        }
                    }
                    catch (Exception ex) { Program.Log(ex); }

            var heard = new List<string>();
            try { if (File.Exists(HistoryFile)) heard.AddRange(File.ReadAllLines(HistoryFile)); }
            catch (Exception ex) { Program.Log(ex); }
            string last = MediaFeed.LastHeard();
            if (last != null) heard.Add(last);
            if (!string.IsNullOrEmpty(chosen)) heard.Add(chosen);
            foreach (string value in heard)
            {
                if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(value))
                {
                    var known = listed.FirstOrDefault(a => a.Value.Equals(value, StringComparison.OrdinalIgnoreCase));
                    if (known.Key != null) add(known.Key, value, ShellIcons.AppsFolderPrefix + value);
                    else if (!Has(Description(value), NotPlayers)) add(NameOfExe(value), value, value);
                }
                else
                {
                    var known = listed.FirstOrDefault(a => a.Value == value);
                    if (known.Key != null) add(known.Key, value, ShellIcons.AppsFolderPrefix + value);
                }
            }
            return found.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static string Description(string exe)
        {
            try { return FileVersionInfo.GetVersionInfo(exe).FileDescription; }
            catch { return null; }
        }

        // Programs that told Windows they open .mp3 files, by their registered name without spaces.
        static HashSet<string> Mp3Apps()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                try
                {
                    using (var list = hive.OpenSubKey(@"Software\RegisteredApplications"))
                        foreach (string name in list == null ? new string[0] : list.GetValueNames())
                            using (var types = hive.OpenSubKey(list.GetValue(name) + @"\FileAssociations"))
                                if (types != null && types.GetValue(".mp3") != null) names.Add(name.Replace(" ", ""));
                }
                catch (Exception ex) { Program.Log(ex); }
            return names;
        }
    }
}
