// Where downloaded wallpapers live. By default photographs are in <install folder>\wallpapers\photos, Aerial clips in
// <install folder>\aerial and online-gallery pictures in the data folder. The user may name another folder
// (@wallpaper-download-dir, any drive or network share): downloads then go to its photos, aerial and online
// subfolders, and the earlier places are still read, so nothing disappears. A folder that cannot be reached (drive
// unplugged, share offline) is checked off the calling thread and simply left out until it is back.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace MacDock
{
    static class WpPlace
    {
        public const int Photos = 0, Clips = 1, Online = 2;
        static readonly string[] Sub = { "photos", "aerial", "online" };

        // The chosen folder, or "" for the default places.
        public static string Chosen { get { return SetCfg.Get("wallpaper-download-dir") ?? ""; } }
        static IEnumerable<string> Earlier { get { return (SetCfg.Get("wallpaper-download-old") ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries); } }

        public static string DefaultRoot { get { return Path.Combine(AppPaths.ExeDir, "wallpapers"); } }

        static string Default(int kind)
        {
            return kind == Photos ? Path.Combine(AppPaths.ExeDir, "wallpapers", "photos") : kind == Clips ? Path.Combine(AppPaths.ExeDir, "aerial") : AppPaths.Setting("online-wallpapers");
        }

        // Where new downloads of a kind are written.
        public static string Folder(int kind) { string c = Chosen; return c.Length == 0 ? Default(kind) : Path.Combine(c, Sub[kind]); }

        // Every folder of a kind that is MacDock's: the current one first, then the defaults and earlier choices.
        public static List<string> All(int kind)
        {
            var list = new List<string> { Folder(kind), Default(kind) };
            if (kind == Photos) list.Add(Path.Combine(AppPaths.ExeDir, "photos")); // where earlier versions put them
            foreach (string root in Earlier) list.Add(Path.Combine(root, Sub[kind]));
            return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // The same, without folders that can't be reached right now: safe to look into.
        public static List<string> Readable(int kind) { return All(kind).Where(d => Reachable(Path.GetPathRoot(d))).ToList(); }

        // The file in the first reachable folder that has it; null when none does.
        // Looked up hundreds of times per Settings rebuild: remember each answer briefly (cleared whenever a download changes).
        // One listing of each download folder instead of one file lookup per picture: with hundreds of pictures on a slow or
        // busy drive the lookups alone took a large part of a second every time a Wallpaper page was built.
        sealed class Listing { public int At; public Dictionary<string, string> Files; }
        static readonly Dictionary<int, Listing> found = new Dictionary<int, Listing>();
        public static void Forget() { lock (found) found.Clear(); }

        public static string Find(int kind, string name)
        {
            Listing l;
            lock (found) found.TryGetValue(kind, out l);
            if (l == null || unchecked(Environment.TickCount - l.At) >= 3000)
            {
                var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string dir in Readable(kind))
                    try
                    {
                        if (!Directory.Exists(dir)) continue;
                        foreach (string path in Directory.EnumerateFiles(dir)) { string n = Path.GetFileName(path); if (!files.ContainsKey(n)) files[n] = path; }
                    }
                    catch (Exception ex) { Program.Log(ex); }
                l = new Listing { At = Environment.TickCount, Files = files };
                lock (found) found[kind] = l;
            }
            string result;
            return l.Files.TryGetValue(name, out result) ? result : null;
        }

        // True when the file sits directly in one of MacDock's download folders: the only files it may delete.
        public static bool Ours(string path)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            return new[] { Photos, Clips, Online }.Any(k => All(k).Any(d => string.Equals(Path.GetFullPath(d).TrimEnd('\\'), dir, StringComparison.OrdinalIgnoreCase)));
        }

        public static IEnumerable<string> OnlineFiles()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string dir in Readable(Online))
                if (Directory.Exists(dir))
                    foreach (string f in Directory.GetFiles(dir, "*.jpg")) if (seen.Add(Path.GetFileName(f))) yield return f;
        }

        // ---- reachability: never wait on a missing drive or share ----

        sealed class Seen { public bool Ok; public int At; public bool Checking; }
        static readonly Dictionary<string, Seen> roots = new Dictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);
        static string home;

        public static event Action Changed; // a drive or share came or went (raised off the calling thread)

        public static bool Reachable(string root)
        {
            if (home == null) home = Path.GetPathRoot(AppPaths.ExeDir);
            if (string.IsNullOrEmpty(root) || string.Equals(root, home, StringComparison.OrdinalIgnoreCase)) return true;
            Seen s;
            lock (roots)
            {
                if (!roots.TryGetValue(root, out s))
                {
                    // a drive letter answers at once; a network share is asked in the background first
                    roots[root] = s = new Seen { Ok = !root.StartsWith(@"\\") && Directory.Exists(root), At = Environment.TickCount };
                    if (!root.StartsWith(@"\\")) return s.Ok;
                }
                else if (s.Checking || unchecked(Environment.TickCount - s.At) < 10000) return s.Ok;
                s.Checking = true;
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool ok = false;
                try { ok = Directory.Exists(root); } catch (Exception ex) { Program.Log(ex); }
                bool moved;
                lock (roots) { moved = ok != s.Ok; s.Ok = ok; s.At = Environment.TickCount; s.Checking = false; }
                if (!moved) return;
                Program.Log("Wallpaper download folder " + root + (ok ? " is reachable" : " cannot be reached"));
                var h = Changed; if (h != null) h();
            });
            return s.Ok;
        }

        public static bool ChosenReachable { get { return Chosen.Length == 0 || Reachable(Path.GetPathRoot(Chosen)); } }

        // ---- choosing (call off the UI thread) ----

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool GetDiskFreeSpaceEx(string dir, out ulong free, out ulong total, out ulong totalFree);

        // "123 GB free", or null when the folder can't be asked.
        public static string FreeSpace(string folder)
        {
            string probe = folder;
            while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe)) probe = Path.GetDirectoryName(probe);
            ulong free, total, all;
            if (string.IsNullOrEmpty(probe) || !GetDiskFreeSpaceEx(probe, out free, out total, out all)) return null;
            return free >= 1UL << 30 ? (free / (double)(1UL << 30)).ToString("0.#") + " GB free" : (free >> 20) + " MB free";
        }

        // False only when the folder's drive answers and has less than "need" bytes free.
        public static bool Fits(string folder, long need)
        {
            ulong free, total, all;
            return !GetDiskFreeSpaceEx(folder, out free, out total, out all) || free >= (ulong)need;
        }

        // null when MacDock can create its subfolders there and write; else why not.
        static string Problem(string folder)
        {
            try
            {
                foreach (string sub in Sub) Directory.CreateDirectory(Path.Combine(folder, sub));
                string test = Path.Combine(folder, Sub[0], "write-test.tmp");
                System.IO.File.WriteAllText(test, "x");
                System.IO.File.Delete(test);
                return null;
            }
            catch (Exception ex) { Program.Log(ex); return "MacDock can't write to that folder."; }
        }

        // Makes "folder" (empty: the default) the download location; the one used before stays readable.
        public static string Choose(string folder)
        {
            folder = (folder ?? "").Trim();
            if (folder.Length > 3) folder = folder.TrimEnd('\\');
            if (folder.Length > 0)
            {
                if (!Path.IsPathRooted(folder) || folder.IndexOf('|') >= 0) return "Choose a full folder path.";
                string why = Problem(folder);
                if (why != null) return why;
            }
            string before = Chosen;
            var earlier = Earlier.ToList();
            if (before.Length > 0) earlier.Add(before);
            earlier = earlier.Where(e => !string.Equals(e, folder, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            SetCfg.Set("wallpaper-download-old", earlier.Count == 0 ? null : string.Join("|", earlier.ToArray()), true);
            SetCfg.Set("wallpaper-download-dir", folder.Length == 0 ? null : folder, true);
            lock (roots) roots.Clear();
            Program.Log("Wallpaper download location: " + (folder.Length == 0 ? "default" : folder));
            return null;
        }

        // Downloaded files that sit somewhere else than the current folders.
        public static List<Tuple<string, string>> Elsewhere()
        {
            var list = new List<Tuple<string, string>>();
            foreach (int kind in new[] { Photos, Clips, Online })
            {
                string to = Folder(kind);
                foreach (string dir in Readable(kind))
                    if (!string.Equals(dir, to, StringComparison.OrdinalIgnoreCase) && Directory.Exists(dir))
                        foreach (string f in Directory.GetFiles(dir))
                            if (!f.EndsWith(".tsv") && !f.EndsWith("CREDITS.txt")) list.Add(Tuple.Create(f, Path.Combine(to, Path.GetFileName(f))));
            }
            return list;
        }

        // Copies each file to the current folders and removes the original once the copy is whole. A file that is busy
        // (the clip now playing) stays where it was and keeps working. Returns how many could not be moved.
        public static int MoveHere()
        {
            int failed = 0, moved = 0;
            foreach (var m in Elsewhere())
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(m.Item2));
                    if (!System.IO.File.Exists(m.Item2))
                    {
                        System.IO.File.Copy(m.Item1, m.Item2 + ".moving", true);
                        System.IO.File.Move(m.Item2 + ".moving", m.Item2);
                    }
                    if (new FileInfo(m.Item2).Length != new FileInfo(m.Item1).Length) { failed++; continue; }
                    System.IO.File.Delete(m.Item1);
                    moved++;
                }
                catch (Exception ex) { failed++; Program.Log(ex); }
            }
            Program.Log("Wallpaper downloads moved: " + moved + ", not moved: " + failed);
            return failed;
        }
    }

    sealed partial class SettingsForm
    {
        static string placeStatus = "";

        void WallpaperLocationPage()
        {
            Head("Download location");
            SetCard c = NewCard();
            string chosen = WpPlace.Chosen, shown = chosen.Length == 0 ? WpPlace.DefaultRoot : chosen;
            bool there = WpPlace.ChosenReachable;
            SetRow at = Info(c, chosen.Length == 0 ? "Default folder" : "Chosen folder", null);
            at.Sub = shown;
            Info(c, "Space", !there ? "Not reachable" : WpPlace.FreeSpace(shown) ?? "Unknown");
            Drill(c, RowSymbol.Folder, "Choose folder...", null, () =>
            {
                using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "Where should downloaded wallpapers go?", SelectedPath = chosen })
                    if (d.ShowDialog(this) == System.Windows.Forms.DialogResult.OK) ChangePlace(d.SelectedPath);
            });
            if (chosen.Length > 0) Drill(c, RowSymbol.Folder, "Use the default folder", null, () => ChangePlace(""));
            Note(!there ? "That drive or share is offline: downloads are paused until it is back." : "Earlier downloads stay where they are and still show.");
            var rest = there ? WpPlace.Elsewhere() : new List<Tuple<string, string>>();
            if (rest.Count > 0)
            {
                c = NewCard();
                long bytes = rest.Sum(m => new FileInfo(m.Item1).Length);
                Drill(c, RowSymbol.Cloud, "Move existing downloads here", rest.Count + " files, " + ((bytes + 524288) / 1048576) + " MB", () => PlaceJob("Moving...", () =>
                {
                    int failed = WpPlace.MoveHere();
                    Aerial.Rescan();
                    Wallpapers.Relocated();
                    return failed == 0 ? "Moved." : failed + " files are in use or couldn't be moved; they stay where they were.";
                }));
            }
            if (placeStatus.Length > 0) Note(placeStatus);
        }

        void ChangePlace(string folder)
        {
            PlaceJob("Checking the folder...", () =>
            {
                string why = WpPlace.Choose(folder);
                if (why == null) Aerial.Rescan();
                return why ?? "";
            });
        }

        void PlaceJob(string busy, Func<string> job)
        {
            placeStatus = busy;
            RebuildWallpaper();
            System.Threading.Tasks.Task.Run(() =>
            {
                try { placeStatus = job(); }
                catch (Exception ex) { Program.Log(ex); placeStatus = "That didn't work. The folder may be offline."; }
                OnUi(RebuildWallpaper);
            });
        }
    }
}
