// Five more widgets: Podcasts (whatever Windows' media controls report, with skip back and ahead), News (a public
// RSS feed for the region, off until switched on), Browser (the bookmarks of Edge or Chrome, read from their own file
// on this PC; history is never read), Tips, and Journal (one Quick Note a day).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Xml;

namespace MacDock
{
    static partial class DeskNet
    {
        // Google News' public RSS for the region, in English.
        static List<NetRow> FetchNews()
        {
            string code = UserRegion.Code.Length == 2 ? UserRegion.Code : "US";
            var xml = new XmlDocument { XmlResolver = null };
            xml.LoadXml(NetFeed.Download("https://news.google.com/rss?hl=en-" + code + "&gl=" + code + "&ceid=" + code + ":en"));
            var rows = new List<NetRow>();
            foreach (XmlNode item in xml.SelectNodes("/rss/channel/item"))
            {
                XmlNode t = item.SelectSingleNode("title"), link = item.SelectSingleNode("link"), source = item.SelectSingleNode("source");
                if (t == null || link == null) continue;
                string title = t.InnerText, from = source == null ? "" : source.InnerText;
                if (from.Length > 0 && title.EndsWith(" - " + from)) title = title.Substring(0, title.Length - from.Length - 3);
                rows.Add(new NetRow { Name = title, Value = link.InnerText, Sub = from });
                if (rows.Count == 12) break;
            }
            return rows;
        }
    }

    static partial class DeskArt
    {
        static void OpenWeb(string url)
        {
            Uri u;
            if (Uri.TryCreate(url, UriKind.Absolute, out u) && (u.Scheme == "http" || u.Scheme == "https")) { Run(u.AbsoluteUri); DeskExpand.Shut(); }
        }

        // ---------- news ----------

        static void NewsRows(Graphics g, List<NetRow> rows, float x, float y, float w, int most, float row, float px, List<KeyValuePair<RectangleF, Action>> hits)
        {
            foreach (NetRow item in rows.Take(most))
            {
                string url = item.Value;
                Para(g, item.Name, px, Ink, new RectangleF(x, y, w, (px + 4) * 2));
                T(g, item.Sub, px - 2.5f, true, Red, x, y + (px + 4) * 2, w, px + 2);
                if (hits != null) Hit(hits, new RectangleF(x, y, w, row - 4), () => OpenWeb(url));
                y += row;
            }
        }

        static void News(Graphics g, DeskItem i, RectangleF r, List<KeyValuePair<RectangleF, Action>> hits)
        {
            Header(g, "News", Red, r.Width);
            if (NetOff(g, DeskNet.News, r, hits)) return;
            List<NetRow> rows = DeskNet.News.Cache.Rows;
            if (i.Size == 0) { if (rows.Count > 0) { Para(g, rows[0].Name, 13, Ink, new RectangleF(16, 36, r.Width - 28, 96)); T(g, rows[0].Sub, 10.5f, true, Red, 16, 138, r.Width - 32, 16); } return; }
            NewsRows(g, rows, 16, 36, r.Width - 30, i.Size == 1 ? 2 : 5, i.Size == 1 ? 62 : 60, 12.5f, null);
        }

        static void NewsView(Graphics g, List<KeyValuePair<RectangleF, Action>> hits)
        {
            NetFeed f = DeskNet.News;
            if (f.Cache.Rows.Count == 0) T(g, !NetCfg.Allowed ? "Allow internet features in Settings" : f.On ? (f.Failed ? "Offline" : "Loading...") : "Switch it on below", 16, false, Dim, 28, 250, 464, 24, StringAlignment.Center);
            NewsRows(g, f.Cache.Rows, 28, 56, 464, 7, 60, 13.5f, hits);
            NetBar(g, f, hits);
        }

        // ---------- browser ----------

        sealed class Mark { public string Name, Url; public bool Reading; }
        static volatile Mark[] marks;
        static volatile string browserName = "";
        static DateTime marksRead;
        static int marksBusy;

        static void ReadMarks()
        {
            if ((DateTime.UtcNow - marksRead).TotalMinutes < 5 || Interlocked.Exchange(ref marksBusy, 1) == 1) return;
            marksRead = DateTime.UtcNow;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var found = new List<Mark>();
                try
                {
                    string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    foreach (var b in new[] { new[] { "Edge", @"Microsoft\Edge" }, new[] { "Chrome", @"Google\Chrome" } })
                    {
                        string file = Path.Combine(local, b[1] + @"\User Data\Default\Bookmarks");
                        if (!File.Exists(file)) continue;
                        var root = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }.DeserializeObject(File.ReadAllText(file, Encoding.UTF8));
                        foreach (object top in ((Dictionary<string, object>)root["roots"]).Values) Walk(top as Dictionary<string, object>, false, found, 0);
                        if (found.Count > 0) { browserName = b[0]; break; }
                    }
                }
                catch (Exception e) { Program.Log("Widget bookmarks: " + e.Message); }
                finally { marks = found.ToArray(); iconVersion++; marksBusy = 0; }
            });
        }

        static void Walk(Dictionary<string, object> node, bool reading, List<Mark> into, int depth)
        {
            if (node == null || depth > 20 || into.Count >= 400) return;
            object type, name, url, children;
            node.TryGetValue("type", out type); node.TryGetValue("name", out name);
            if (type as string == "url" && node.TryGetValue("url", out url)) { into.Add(new Mark { Name = name as string ?? "", Url = url as string ?? "", Reading = reading }); return; }
            string folder = (name as string ?? "").ToLowerInvariant();
            if (node.TryGetValue("children", out children) && children is IEnumerable)
                foreach (object c in (IEnumerable)children) Walk(c as Dictionary<string, object>, reading || folder.Contains("reading"), into, depth + 1);
        }

        static void MarkGrid(Graphics g, List<Mark> l, RectangleF a, int cols, int rows, List<KeyValuePair<RectangleF, Action>> hits)
        {
            float w = a.Width / cols, h = a.Height / rows, s = Math.Min(w - 30, h - 20);
            for (int k = 0; k < Math.Min(l.Count, cols * rows); k++)
            {
                Mark m = l[k];
                float cx = a.X + (k % cols) * w + w / 2, y = a.Y + (k / cols) * h;
                Fill(g, Faint, new RectangleF(cx - s / 2, y, s, s), s * 0.24f);
                string label = m.Name.Length > 0 ? m.Name : m.Url;
                T(g, label.Substring(0, 1).ToUpperInvariant(), s * 0.46f, true, Blue, cx - s / 2, y, s, s, StringAlignment.Center);
                T(g, label, 11, false, Ink, cx - w / 2 + 3, y + s + 3, w - 6, 15, StringAlignment.Center);
                string url = m.Url;
                if (hits != null) Hit(hits, new RectangleF(cx - s / 2, y, s, s), () => OpenWeb(url));
            }
        }

        static void Browser(Graphics g, DeskItem i, RectangleF r, List<KeyValuePair<RectangleF, Action>> hits)
        {
            ReadMarks();
            Header(g, browserName.Length > 0 ? "Favourites  ·  " + browserName : "Favourites", Blue, r.Width);
            Mark[] all = marks;
            if (all == null || all.Length == 0) { T(g, all == null ? "Loading..." : "No bookmarks found", 13, false, Dim, 8, r.Height / 2 - 4, r.Width - 16, 20, StringAlignment.Center); return; }
            var top = all.Where(m => !m.Reading).ToList();
            MarkGrid(g, top, new RectangleF(10, 36, r.Width - 20, r.Height - 40), i.Size == 0 ? 2 : 4, i.Size == 1 ? 2 : i.Size == 2 ? 4 : 2, hits);
        }

        static void BrowserView(Graphics g, List<KeyValuePair<RectangleF, Action>> hits)
        {
            ReadMarks();
            Mark[] all = marks ?? new Mark[0];
            T(g, "Favourites", 14, true, Dim, 28, 54, 300, 20);
            MarkGrid(g, all.Where(m => !m.Reading).ToList(), new RectangleF(24, 80, 472, 270), 5, 3, hits);
            T(g, "Reading list", 14, true, Dim, 28, 360, 300, 20);
            var later = all.Where(m => m.Reading).Take(4).ToList();
            if (later.Count == 0) T(g, "A bookmark folder named \"Reading list\" shows here", 12.5f, false, Dim, 28, 390, 464, 20);
            for (int k = 0; k < later.Count; k++)
            {
                Mark m = later[k]; var row = new RectangleF(24, 386 + k * 40, 472, 34);
                Fill(g, Faint, row, 10);
                T(g, m.Name.Length > 0 ? m.Name : m.Url, 13, false, Ink, 38, row.Y, 444, 34);
                Hit(hits, row, () => OpenWeb(m.Url));
            }
        }

        // ---------- tips ----------

        static readonly string[] TipList =
        {
            "Drag one desktop widget onto another of the same size to make a stack, then scroll over it.",
            "Right-click a widget to change its size or open the widget gallery.",
            "Click a widget to see more; click anywhere else or press Esc to close it.",
            "Press Windows + Shift + S to capture part of the screen.",
            "Press Windows + V to see your clipboard history.",
            "Press Windows + . for the emoji and symbol panel.",
            "Press Windows + D to show the desktop and your widgets.",
            "Type a sum into the Calculator widget with the keyboard once it is open.",
            "Press Windows + Ctrl + D for a new virtual desktop.",
            "Delete a note or reminder by mistake? Press Undo within five seconds.",
        };
        public static int TipShift;
        static string Tip { get { return TipList[(((DateTime.Now.DayOfYear * 4 + DateTime.Now.Hour / 6 + TipShift) % TipList.Length) + TipList.Length) % TipList.Length]; } }

        static void Tips(Graphics g, DeskItem i, RectangleF r)
        {
            Header(g, "Tips", Yellow, r.Width);
            Para(g, Tip, i.Size == 0 ? 14 : i.Size == 1 ? 18 : 24, Ink, new RectangleF(16, 40, r.Width - 30, r.Height - 50));
        }

        static void TipsView(Graphics g, List<KeyValuePair<RectangleF, Action>> hits)
        {
            Dot(g, Faint, 260, 150, 62);
            T(g, "?", 64, true, Yellow, 198, 88, 124, 124, StringAlignment.Center);
            Para(g, Tip, 22, Ink, new RectangleF(60, 250, 410, 180));
            Pill(g, hits, new RectangleF(140, 480, 110, 34), "Previous", false, () => TipShift--);
            Pill(g, hits, new RectangleF(270, 480, 110, 34), "Next tip", true, () => TipShift++);
        }

        // ---------- journal ----------

        static string JournalHead(DateTime day) { return "Journal " + day.ToString("d MMM yyyy", CultureInfo.InvariantCulture); }
        static List<NoteItem> Entries() { return QuickNotes.All.Where(n => (n.Text ?? "").StartsWith("Journal ", StringComparison.Ordinal)).OrderByDescending(n => n.Modified).ToList(); }

        static void WriteToday()
        {
            Rectangle tile = DeskExpand.Area;
            DeskWindow from = DeskExpand.From;
            if (from != null) tile = from.Bounds;
            After(() =>
            {
                string head = JournalHead(DateTime.Today);
                NoteItem n = QuickNotes.All.Find(x => (x.Text ?? "").StartsWith(head, StringComparison.Ordinal));
                if (n == null) { n = QuickNotes.Create(); QuickNotes.Write(n, head + "\r\n"); }
                IslandForm.NoteFromDesk(n, tile);
            });
        }

        static void Journal(Graphics g, DeskItem i, RectangleF r, List<KeyValuePair<RectangleF, Action>> hits)
        {
            Header(g, "Journal", Purple, r.Width);
            List<NoteItem> l = Entries();
            bool today = l.Exists(n => n.Text.StartsWith(JournalHead(DateTime.Today), StringComparison.Ordinal));
            T(g, DateTime.Today.ToString(i.Size == 0 ? "ddd d MMM" : "dddd d MMMM"), i.Size == 0 ? 17 : 22, true, Ink, 16, 36, r.Width - 32, 28);
            T(g, today ? "Today is written" : "Nothing written today", 11.5f, false, Dim, 16, 66, r.Width - 32, 18);
            Pill(g, hits, new RectangleF(16, i.Size == 2 ? 92 : r.Height - 44, 128, 30), today ? "Open today" : "Write", true, WriteToday);
            if (i.Size != 2) return;
            float y = 140;
            foreach (NoteItem n in l.Take(4)) { NoteRow(g, n, 18, y, r.Width - 34, 13.5f, 1); y += 48; }
        }

        static void JournalView(Graphics g, List<KeyValuePair<RectangleF, Action>> hits)
        {
            List<NoteItem> l = Entries();
            if (l.Count == 0) T(g, "No entries yet", 16, false, Dim, 28, 250, 464, 24, StringAlignment.Center);
            float y = 60;
            foreach (NoteItem item in l.Take(6))
            {
                NoteItem n = item; var row = new RectangleF(24, y, 472, 66);
                Fill(g, Faint, row, 14);
                NoteRow(g, n, 40, y + 12, 440, 15, 1);
                Hit(hits, row, () => { Rectangle tile = DeskExpand.Area; After(() => IslandForm.NoteFromDesk(n, tile)); });
                y += 72;
            }
            Pill(g, hits, new RectangleF(180, 508, 160, 34), "Write today", true, WriteToday);
        }

        // ---------- podcasts ----------

        static void Skip(double by)
        {
            MediaTimeline t = MediaFeed.Timeline;
            if (t != null && t.CanSeek) MediaFeed.Seek(Math.Max(0, Math.Min(t.Duration, t.Now + by)));
        }

        static void PodcastButtons(Graphics g, float cx, float cy, float k, bool playing, List<KeyValuePair<RectangleF, Action>> hits)
        {
            using (var b = new SolidBrush(Ink))
            {
                if (playing) { g.FillRectangle(b, cx - 7 * k, cy - 9 * k, 5 * k, 18 * k); g.FillRectangle(b, cx + 2 * k, cy - 9 * k, 5 * k, 18 * k); }
                else g.FillPolygon(b, new[] { new PointF(cx - 6 * k, cy - 10 * k), new PointF(cx + 10 * k, cy), new PointF(cx - 6 * k, cy + 10 * k) });
            }
            Hit(hits, new RectangleF(cx - 18, cy - 17, 36, 34), () => System.Threading.Tasks.Task.Run((Action)MediaFeed.TogglePlayPause));
            Pill(g, hits, new RectangleF(cx - 40 * k - 38, cy - 13, 38, 26), "-15", false, () => Skip(-15), 11);
            Pill(g, hits, new RectangleF(cx + 40 * k, cy - 13, 38, 26), "+30", false, () => Skip(30), 11);
        }

        static void Podcasts(Graphics g, DeskItem i, RectangleF r, List<KeyValuePair<RectangleF, Action>> hits)
        {
            MediaInfo m = MacDock.Feed.Media;
            string title = m == null ? "Nothing playing" : m.Title, by = m == null ? "Play a podcast in any app" : m.Artist;
            bool playing = m != null && m.Playing;
            if (m != null)
            {
                if (i.Size == 0) OpenOn(hits, new RectangleF(14, 14, 58, 58), new RectangleF(14, 78, 140, 33));
                else if (i.Size == 1) OpenOn(hits, new RectangleF(14, 14, 136, 136), new RectangleF(164, 28, 166, 41));
                else OpenOn(hits, new RectangleF(66, 16, 212, 212), new RectangleF(20, 236, 304, 40));
            }
            if (i.Size == 0)
            {
                AlbumArt(g, m, new RectangleF(14, 14, 58, 58), 10);
                T(g, title, 12.5f, true, Ink, 14, 78, 140, 17); T(g, by, 11, false, Purple, 14, 96, 140, 15);
                PodcastButtons(g, 82, 138, 0.75f, playing, hits);
                return;
            }
            RectangleF art = i.Size == 1 ? new RectangleF(14, 14, 136, 136) : new RectangleF(66, 16, 212, 212);
            AlbumArt(g, m, art, 14);
            if (i.Size == 1)
            {
                T(g, title, 15, true, Ink, 164, 28, 166, 22); T(g, by, 12.5f, false, Purple, 164, 51, 166, 18);
                Progress(g, new RectangleF(166, 80, 162, 5), Color.FromArgb(50, Ink), Purple, hits, true);
                PodcastButtons(g, 247, 128, 0.9f, playing, hits);
            }
            else
            {
                T(g, title, 16, true, Ink, 20, 236, 304, 22, StringAlignment.Center); T(g, by, 13, false, Purple, 20, 258, 304, 18, StringAlignment.Center);
                Progress(g, new RectangleF(24, 282, 296, 5), Color.FromArgb(50, Ink), Purple, hits, false);
                PodcastButtons(g, 172, 316, 1.1f, playing, hits);
            }
        }

        static void PodcastsView(Graphics g, List<KeyValuePair<RectangleF, Action>> hits)
        {
            MediaInfo m = MacDock.Feed.Media;
            AlbumArt(g, m, new RectangleF(110, 56, 300, 300), 20);
            if (m != null) OpenOn(hits, new RectangleF(110, 56, 300, 300), new RectangleF(40, 370, 440, 54));
            T(g, m == null ? "Nothing playing" : m.Title, 20, true, Ink, 40, 370, 440, 28, StringAlignment.Center);
            T(g, m == null ? "Play a podcast in any app or browser" : m.Artist, 14, false, Purple, 40, 402, 440, 22, StringAlignment.Center);
            Progress(g, new RectangleF(60, 440, 400, 6), Color.FromArgb(50, Ink), Purple, hits, true);
            PodcastButtons(g, 260, 508, 1.5f, m != null && m.Playing, hits);
        }
    }
}
