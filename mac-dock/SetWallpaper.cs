// Settings page "Wallpaper": the master switch and mode, the pictures in folding groups (photographs are downloaded
// from their tiles), the other sources on pages of their own (online gallery, aerial videos), auto change (WpAuto.cs)
// and the photo credits on a Credits page.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MacDock
{
    // Line symbols in the SF Symbols manner on a small coloured plate, for settings rows.
    static class RowSymbol
    {
        public const int None = 0, Pictures = 1, Globe = 2, Play = 3, Folder = 4, People = 5, Clock = 6, Cloud = 7, Trash = 8;

        // One symbol per kind of scene, for the rows nested under a group.
        static readonly string[] Scenes = { "Featured", "Mountains", "Coast", "Forest", "Desert", "Lakes", "Snow", "Cities", "Night sky", "Aurora", "Flowers", "Textures", "Aerial", "Waterfalls", "Fog", "Autumn", "Tropical", "Landscapes", "Space", "Underwater" };
        static readonly int[] SceneColours = { 0xFF9F0A, 0x5E7A99, 0x0A84FF, 0x30B050, 0xE08A2E, 0x32ADE6, 0x7FB6E8, 0x8E5BD9, 0x3F3D8F, 0x14A89B, 0xFF5F96, 0x8E8E93, 0x2E9BD6, 0x1E88C8, 0x9AA3AD, 0xD9622B, 0x12A66A, 0x5E7A99, 0x3F3D8F, 0x0A7FB5 };
        const int FirstScene = 100;

        public static int Scene(string name) { int i = Array.IndexOf(Scenes, name); return i < 0 ? Pictures : FirstScene + i; }

        static void DrawScene(Graphics g, int i, RectangleF r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = SetUi.Round(r, 6.5f)) using (var b = new SolidBrush(Color.FromArgb(255, Color.FromArgb(SceneColours[i])))) g.FillPath(b, path);
            var state = g.Save();
            g.TranslateTransform(r.X + r.Width / 2, r.Y + r.Height / 2);
            g.ScaleTransform(r.Width / 24f, r.Height / 24f);
            using (var p = new Pen(Color.White, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var w = new SolidBrush(Color.White))
                switch (Scenes[i])
                {
                    case "Featured": // star
                        var star = new PointF[10];
                        for (int k = 0; k < 10; k++) { double a = -Math.PI / 2 + k * Math.PI / 5; float rad = k % 2 == 0 ? 7.5f : 3.2f; star[k] = new PointF((float)(rad * Math.Cos(a)), (float)(rad * Math.Sin(a)) + 0.5f); }
                        g.FillPolygon(w, star); break;
                    case "Mountains": case "Landscapes": g.DrawLines(p, new[] { new PointF(-8, 5), new PointF(-2.5f, -5), new PointF(1, 1), new PointF(3.5f, -2), new PointF(8, 5), new PointF(-8, 5) }); break;
                    case "Coast": // two waves
                        for (int k = 0; k < 2; k++) g.DrawCurve(p, new[] { new PointF(-8, -2 + k * 5), new PointF(-4, -5 + k * 5), new PointF(0, -2 + k * 5), new PointF(4, -5 + k * 5), new PointF(8, -2 + k * 5) }); break;
                    case "Forest": g.DrawLines(p, new[] { new PointF(0, -8), new PointF(-5.5f, 2.5f), new PointF(5.5f, 2.5f), new PointF(0, -8) }); g.DrawLine(p, 0, 2.5f, 0, 7); break;
                    case "Desert": // sun
                        g.DrawEllipse(p, -3, -3, 6, 6);
                        for (int k = 0; k < 8; k++) { double a = k * Math.PI / 4; g.DrawLine(p, (float)(5 * Math.Cos(a)), (float)(5 * Math.Sin(a)), (float)(7.5 * Math.Cos(a)), (float)(7.5 * Math.Sin(a))); } break;
                    case "Lakes": case "Underwater": g.DrawBezier(p, 0, -8, -8, 1, -5, 7, 0, 7); g.DrawBezier(p, 0, -8, 8, 1, 5, 7, 0, 7); break; // drop
                    case "Snow": for (int k = 0; k < 3; k++) { double a = Math.PI / 2 + k * Math.PI / 3; g.DrawLine(p, (float)(7.5 * Math.Cos(a)), (float)(7.5 * Math.Sin(a)), (float)(-7.5 * Math.Cos(a)), (float)(-7.5 * Math.Sin(a))); } break;
                    case "Cities": g.DrawRectangle(p, -7.5f, -1, 4.5f, 8); g.DrawRectangle(p, -3, -7, 5.5f, 14); g.DrawRectangle(p, 2.5f, 1, 5, 6); break;
                    case "Night sky": case "Space": // moon
                        using (var moon = new GraphicsPath()) { moon.AddArc(-7, -7, 14, 14, 20, 280); moon.AddBezier(moon.GetLastPoint(), new PointF(-4, -4), new PointF(-1, 5), new PointF(6.6f, 2.4f)); g.FillPath(w, moon); } break;
                    case "Aurora": for (int k = -1; k <= 1; k++) g.DrawBezier(p, k * 5 - 1, -7, k * 5 + 3, -3, k * 5 - 3, 2, k * 5 + 1, 7); break;
                    case "Flowers": for (int k = 0; k < 5; k++) { double a = -Math.PI / 2 + k * 2 * Math.PI / 5; g.DrawEllipse(p, (float)(4.4 * Math.Cos(a)) - 2.7f, (float)(4.4 * Math.Sin(a)) - 2.7f, 5.4f, 5.4f); } g.FillEllipse(w, -1.7f, -1.7f, 3.4f, 3.4f); break;
                    case "Textures": for (int k = 0; k < 9; k++) g.FillEllipse(w, -6.5f + (k % 3) * 5, -6.5f + (k / 3) * 5, 2.6f, 2.6f); break;
                    case "Aerial": g.DrawEllipse(p, -7.5f, -7.5f, 15, 15); g.DrawLines(p, new[] { new PointF(-4, 2), new PointF(0, -4.5f), new PointF(4, 2), new PointF(0, 0), new PointF(-4, 2) }); break;
                    case "Waterfalls": for (int k = -1; k <= 1; k++) g.DrawLine(p, k * 4.5f, -7, k * 4.5f, 3 + (k == 0 ? 2 : 0)); g.DrawLine(p, -7, 7.5f, 7, 7.5f); break;
                    case "Fog": g.DrawLine(p, -7, -5, 4, -5); g.DrawLine(p, -4, 0, 7, 0); g.DrawLine(p, -7, 5, 3, 5); break;
                    case "Autumn": // leaf
                        g.DrawBezier(p, -6, 6, -8, -4, 0, -8, 7, -7); g.DrawBezier(p, -6, 6, 4, 8, 8, 0, 7, -7); g.DrawLine(p, -7.5f, 7.5f, 2, -2); break;
                    case "Tropical": // palm
                        g.DrawBezier(p, 1, 8, 2, 3, 1, -1, -0.5f, -3);
                        g.DrawBezier(p, -0.5f, -3, -3, -7, -6, -6, -8, -2); g.DrawBezier(p, -0.5f, -3, 2, -8, 5, -7, 8, -3); g.DrawBezier(p, -0.5f, -3, -2, -3, -4, -1, -5, 2); break;
                }
            g.Restore(state);
        }

        public static void Draw(Graphics g, int kind, RectangleF r)
        {
            if (kind >= FirstScene) { DrawScene(g, kind - FirstScene, r); return; }
            Color[] plate = { Color.Gray, Color.FromArgb(255, 95, 150), Color.FromArgb(10, 132, 255), Color.FromArgb(94, 92, 230), Color.FromArgb(255, 159, 10), Color.FromArgb(48, 176, 100), Color.FromArgb(255, 69, 58), Color.FromArgb(10, 132, 255), Color.FromArgb(142, 142, 147) };
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = SetUi.Round(r, 6.5f)) using (var b = new SolidBrush(plate[kind])) g.FillPath(b, path);
            float x = r.X + r.Width / 2, y = r.Y + r.Height / 2;
            using (var p = new Pen(Color.White, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var w = new SolidBrush(Color.White))
            {
                if (kind == Pictures)
                {
                    using (var f = SetUi.Round(new RectangleF(x - 7, y - 5, 14, 11), 2.5f)) g.DrawPath(p, f);
                    g.FillEllipse(w, x - 4.5f, y - 3, 3, 3);
                    g.DrawLines(p, new[] { new PointF(x - 5, y + 4.5f), new PointF(x - 1, y + 1), new PointF(x + 1, y + 2.5f), new PointF(x + 3.5f, y), new PointF(x + 6, y + 2.5f) });
                }
                else if (kind == Globe) { g.DrawEllipse(p, x - 7, y - 7, 14, 14); g.DrawEllipse(p, x - 3, y - 7, 6, 14); g.DrawLine(p, x - 7, y, x + 7, y); }
                else if (kind == Play) g.FillPolygon(w, new[] { new PointF(x - 4, y - 6), new PointF(x + 6.5f, y), new PointF(x - 4, y + 6) });
                else if (kind == Folder) g.DrawLines(p, new[] { new PointF(x - 7, y + 5), new PointF(x - 7, y - 5), new PointF(x - 2, y - 5), new PointF(x, y - 3), new PointF(x + 7, y - 3), new PointF(x + 7, y + 5), new PointF(x - 7, y + 5) });
                else if (kind == People) { g.DrawEllipse(p, x - 3, y - 7, 6, 6); g.DrawArc(p, x - 6.5f, y + 1, 13, 11, 180, 180); }
                else if (kind == Clock) { g.DrawEllipse(p, x - 7, y - 7, 14, 14); g.DrawLines(p, new[] { new PointF(x, y - 4), new PointF(x, y), new PointF(x + 3, y + 2) }); }
                else if (kind == Cloud) WallBadge.Cloud(g, p, x, y, 1);
                else if (kind == Trash) { g.DrawLine(p, x - 6, y - 4, x + 6, y - 4); g.DrawLine(p, x - 2, y - 6.5f, x + 2, y - 6.5f); g.DrawLines(p, new[] { new PointF(x - 4.5f, y - 4), new PointF(x - 3.5f, y + 6.5f), new PointF(x + 3.5f, y + 6.5f), new PointF(x + 4.5f, y - 4) }); }
            }
        }
    }

    // What a picture tile says about its download, as macOS Wallpaper does: nothing once it is here; otherwise a small
    // glass disc in the bottom-right corner with a cloud (click to download) or the progress ring (click to cancel).
    static class WallBadge
    {
        public const int None = -1000, Get = -1, Waiting = -2, Play = -3, Off = -4, Failed = -5;
        // 0..99: downloading at that percentage; -100..-199: cancelled there, can be resumed.

        public static int Of(IList<WpStore.Photo> photos)
        {
            if (photos.Count == 0 || photos.All(p => WpStore.Has(p))) return None;
            var states = photos.Select(p => p.Now).ToList();
            int percent = (int)photos.Average(p => WpStore.Has(p) ? 100 : p.Percent);
            if (states.Contains(WpStore.State.Downloading)) return Math.Min(99, percent);
            if (states.Contains(WpStore.State.Queued)) return Waiting;
            if (states.Contains(WpStore.State.Failed)) return Failed;
            return states.Contains(WpStore.State.Paused) ? -100 - Math.Min(99, percent) : Get;
        }

        public static int Of(Aerial.Clip a)
        {
            int percent = a.Total > 0 ? (int)Math.Max(0, Math.Min(99, a.Done * 100 / a.Total)) : 0;
            switch (a.Now)
            {
                case Aerial.State.Ready: return None;
                case Aerial.State.Downloading: return percent;
                case Aerial.State.Queued: return Waiting;
                case Aerial.State.Failed: return Failed;
                case Aerial.State.Paused: return -100 - percent;
                default: return Get;
            }
        }

        // icloud.and.arrow.down
        public static void Cloud(Graphics g, Pen p, float x, float y, float s)
        {
            using (var path = new GraphicsPath())
            {
                path.AddArc(x - 7.5f * s, y - 2.5f * s, 7 * s, 7 * s, 90, 180);
                path.AddArc(x - 4.5f * s, y - 7 * s, 9 * s, 9 * s, 190, 160);
                path.AddArc(x + 0.5f * s, y - 2.5f * s, 7 * s, 7 * s, 270, 180);
                g.DrawPath(p, path);
            }
            g.DrawLine(p, x, y, x, y + 8 * s);
            g.DrawLines(p, new[] { new PointF(x - 3 * s, y + 5 * s), new PointF(x, y + 8 * s), new PointF(x + 3 * s, y + 5 * s) });
        }

        public static void Draw(Graphics g, Rectangle r, int badge)
        {
            if (badge == Off) { using (var grey = new SolidBrush(Color.FromArgb(170, 70, 70, 76))) g.FillRectangle(grey, r); return; }
            if (badge == Play)
            {
                float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
                using (var plate = new SolidBrush(Color.FromArgb(140, 20, 20, 24))) g.FillEllipse(plate, cx - 17, cy - 17, 34, 34);
                g.FillPolygon(Brushes.White, new[] { new PointF(cx - 5, cy - 8), new PointF(cx + 9, cy), new PointF(cx - 5, cy + 8) });
                return;
            }
            using (var shade = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillRectangle(shade, r); // dimmed until it is here
            float x = r.Right - 19, y = r.Bottom - 19;
            using (var plate = new SolidBrush(Color.FromArgb(165, 28, 28, 32))) g.FillEllipse(plate, x - 13, y - 13, 26, 26);
            using (var rim = new Pen(Color.FromArgb(75, 255, 255, 255), 1f)) g.DrawEllipse(rim, x - 13, y - 13, 26, 26);
            Color ink = badge == Failed ? Color.FromArgb(255, 159, 10) : Color.White;
            using (var p = new Pen(ink, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (badge == Get || badge == Failed) Cloud(g, p, x, y - 0.5f, 0.9f);
                else if (badge == Waiting) { g.DrawEllipse(p, x - 7, y - 7, 14, 14); g.DrawLines(p, new[] { new PointF(x, y - 4), new PointF(x, y), new PointF(x + 3, y + 2) }); }
                else
                {
                    float part = (badge >= 0 ? badge : -100 - badge) / 100f;
                    using (var dim = new Pen(Color.FromArgb(80, 255, 255, 255), 2.5f)) g.DrawEllipse(dim, x - 9, y - 9, 18, 18);
                    using (var ring = new Pen(Color.White, 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(ring, x - 9, y - 9, 18, 18, -90, Math.Max(8, 360 * part));
                    if (badge >= 0) g.FillRectangle(Brushes.White, x - 3, y - 3, 6, 6); // stop
                    else Cloud(g, p, x, y - 0.5f, 0.55f);
                }
            }
        }
    }

    sealed partial class SettingsForm
    {
        // Thumbnails never change: keep them for the life of the dock.
        static readonly Dictionary<string, Bitmap> thumbs = new Dictionary<string, Bitmap>();
        System.Windows.Forms.Timer storeTick;
        readonly List<Tuple<SetWallGrid, int, List<WpStore.Photo>>> storeTiles = new List<Tuple<SetWallGrid, int, List<WpStore.Photo>>>();

        // The tiny preview that ships with the app.
        static Bitmap Small(WpStore.Photo p)
        {
            Bitmap b;
            lock (thumbs) if (thumbs.TryGetValue(p.File, out b)) return b;
            string file = WpStore.Preview(p);
            if (!File.Exists(file)) return null; // no preview yet
            try { using (var src = new Bitmap(file)) b = new Bitmap(src); }
            catch (Exception ex) { Program.Log(ex); return null; }
            lock (thumbs) thumbs[p.File] = b;
            return b;
        }

        // A set's preview: dawn, midday, late afternoon and night side by side.
        static Bitmap SetPreview(Wallpapers.DaySet set)
        {
            Bitmap b;
            lock (thumbs) if (thumbs.TryGetValue("day|" + set.Name, out b)) return b;
            b = new Bitmap(256, 160);
            using (var g = Graphics.FromImage(b))
                for (int m = 0; m < 4; m++)
                {
                    Bitmap one = Small(set.Photos[m]);
                    if (one != null) g.DrawImage(one, new Rectangle(m * 64, 0, 64, 160), new Rectangle(m * one.Width / 4, 0, one.Width / 4, one.Height), GraphicsUnit.Pixel);
                }
            if (set.Photos.All(p => Small(p) != null)) lock (thumbs) thumbs["day|" + set.Name] = b; // incomplete: draw again once the previews arrive
            return b;
        }

        // A row that opens something; the click is handled after it returns, because the page is rebuilt under it.
        SetRow Drill(SetCard card, int symbol, string label, string value, Action go)
        {
            SetRow row = Link(card, label, value, () => BeginInvoke(go));
            row.Symbol = symbol;
            return row;
        }

        static string Megabytes(IEnumerable<WpStore.Photo> photos) { return Math.Max(1, (photos.Sum(p => p.Bytes) + 524288) / 1048576) + " MB"; }

        void WallpaperPage()
        {
            WatchStore();
            storeTiles.Clear();
            Head("Wallpaper");
            SetCard c = NewCard();
            int look = Wallpapers.Look, mode = Wallpapers.Mode;
            Toggle(c, "Use a MacDock wallpaper", Wallpapers.On, v => ApplyWallpaper(() => v ? Wallpapers.TurnOn() : Wallpapers.Disable()));
            var modes = new SetModeBar { Selected = mode, Tag = "grid" };
            modes.Picked += i => ApplyWallpaper(() => Wallpapers.SetMode(i));
            Add(modes);
            if (mode == 0) TimeOfDay();
            else if (mode == 1) Note("Light or dark picture follows the Windows theme.");
            else
            {
                c = NewCard();
                PickerRow(c, "Appearance", new[] { "Light", "Dark" }, look == 2 ? 1 : 0, i =>
                {
                    SetCfg.Set("wallpaper-look", Wallpapers.Looks[i + 1].ToLowerInvariant(), false);
                    return Wallpapers.SetMode(2);
                }, "Couldn't change the appearance.");
            }

            Head("Pictures");
            if (openGroup == Unset)
            {
                // first time: the group of the picture in use, else Photo Stills
                openGroup = mode == 0 ? TimeGroup : Wallpapers.IsAerial ? AerialsGroup : Photos;
                openKind = Wallpapers.Chosen >= 0 ? Wallpapers.Category(Wallpapers.Chosen) : null;
            }
            DaySetGroup();
            AerialGroup();
            PhotoGroup(mode);
            OnlineGroup();

            Head("More pictures");
            c = NewCard();
            Drill(c, RowSymbol.Folder, "Download location", WpPlace.Chosen.Length == 0 ? "Default" : !WpPlace.ChosenReachable ? "Offline" : WpPlace.Chosen, () => { placeStatus = ""; GoTo("wallpaper-location", true); });
            Drill(c, RowSymbol.Clock, "Auto change", WpAuto.On ? "Every " + WpAuto.Intervals[WpAuto.Interval].ToLowerInvariant() : "Off", () => GoTo("wallpaper-auto", true));
            Drill(c, RowSymbol.Folder, "Choose from file...", null, () =>
            {
                using (var d = new OpenFileDialog())
                {
                    d.Title = "Choose a wallpaper";
                    d.Filter = "Images (*.jpg;*.jpeg;*.png;*.bmp;*.gif)|*.jpg;*.jpeg;*.png;*.bmp;*.gif|All files (*.*)|*.*";
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    string f = d.FileName;
                    ApplyWallpaper(() => { Wallpapers.Release(); return SetSys.SetWallpaper(f); });
                }
            });
            PickerRow(c, "Picture style", SetSys.StyleNames, SetSys.StyleIndex(), i => SetSys.SetStyle(i), "Couldn't change the picture style.");

            c = NewCard();
            Drill(c, RowSymbol.People, "Credits", "Photographers and licences", () => GoTo("wallpaper-credits", true));
            statusNote = Note("");
        }

        static readonly HashSet<string> previewAsked = new HashSet<string>(); // fetched once by itself; the row retries
        const int Unset = -2, Closed = -1, TimeGroup = 0, AerialsGroup = 1, Photos = 2, OnlineSaved = 3;
        static int openGroup = Unset;
        static string openKind; // the open category inside Photo Stills (null: the first)
        const int Nest = 22;

        // A row inside an open group.
        SetRow Inner(SetCard card, int symbol, string label, string value, Action go)
        {
            SetRow row = Drill(card, symbol, label, value, go);
            row.Indent = Nest;
            return row;
        }

        void PhotoGroup(int mode)
        {
            var all = Enumerable.Range(0, Wallpapers.Count).ToList();
            if (all.Count == 0) { Empty("Photo Stills", "photos\\catalog.tsv lists none"); return; }
            var kinds = all.Select(Wallpapers.Category).Distinct().ToList();
            bool holds = Wallpapers.On && mode != 0 && Wallpapers.Chosen >= 0;
            if (!Group(Photos, RowSymbol.Pictures, "Photo Stills", "Real photographs in " + kinds.Count + " categories", all.Count(Wallpapers.Available) + " of " + all.Count + " downloaded")) return;
            if (openKind == null) openKind = kinds[0];
            SetCard c = NewCard();
            var absent = all.SelectMany(Wallpapers.PhotosOf).Where(p => !WpStore.Has(p)).ToList();
            if (absent.Count > 0) DownloadGroup(c, absent);
            foreach (string each in kinds)
            {
                string kind = each;
                var part = all.Where(i => Wallpapers.Category(i) == kind).ToList();
                bool open = openKind == kind;
                if (c == null) c = NewCard();
                SetRow row = Inner(c, RowSymbol.Scene(kind), kind, part.Count(Wallpapers.Available) + " of " + part.Count + " downloaded", () => { openKind = openKind == kind ? "" : kind; RebuildWallpaper(); });
                row.Down = open;
                if (!open) continue;
                var bare = part.SelectMany(Wallpapers.PhotosOf).Where(p => p.Thumb != null && !File.Exists(WpStore.Preview(p))).ToList();
                if (bare.Count > 0)
                {
                    if (previewAsked.Add(kind)) WpStore.LoadPreviews(bare);
                    Inner(c, RowSymbol.Cloud, WpStore.LoadingPreviews ? "Loading previews..." : "Load previews", bare.Count + " small pictures", () => WpStore.LoadPreviews(bare));
                }
                var missing = part.SelectMany(Wallpapers.PhotosOf).Where(p => !WpStore.Has(p)).ToList();
                if (missing.Count > 0) { DownloadGroup(c, missing); c.Rows.Last().Indent = Nest; }
                StillGrid(part, holds && part.Contains(Wallpapers.Chosen));
                c = null; // the categories after this one continue below its pictures
            }
        }

        void StillGrid(List<int> shown, bool holds)
        {
            var grid = new SetWallGrid();
            grid.Tag = "grid";
            for (int n = 0; n < shown.Count; n++)
            {
                int i = shown[n];
                var files = Wallpapers.PhotosOf(i);
                var cell = new SetWallGrid.Cell { Title = Wallpapers.Name(i), Thumb = Small(files[0]) };
                cell.Badge = Wallpapers.Available(i) ? WallBadge.None : WallBadge.Of(files);
                storeTiles.Add(Tuple.Create(grid, n, files));
                grid.Cells.Add(cell);
            }
            grid.Selected = holds ? shown.IndexOf(Wallpapers.Chosen) : -1;
            grid.Asked += (n, at) => PhotoMenu(at, shown[n]);
            // one click: a downloaded picture is applied; otherwise it downloads, and a second click cancels
            grid.Picked += pick => BeginInvoke((Action)(() =>
            {
                int i = shown[pick];
                if (Wallpapers.Available(i)) ApplyWallpaper(() => Wallpapers.Enable(i, Wallpapers.Look));
                else Fetch(Wallpapers.PhotosOf(i));
            }));
            Add(grid);
            FailureNote(shown.SelectMany(Wallpapers.PhotosOf));
        }

        void Fetch(IList<WpStore.Photo> files)
        {
            if (files.Any(p => p.Now == WpStore.State.Downloading || p.Now == WpStore.State.Queued)) WpStore.Cancel(files);
            else WpStore.Start(files);
            RebuildWallpaper();
        }

        // a failed download says so right under its pictures
        void FailureNote(IEnumerable<WpStore.Photo> photos)
        {
            var failed = photos.FirstOrDefault(p => p.Now == WpStore.State.Failed);
            if (failed != null) Note(failed.Title + ": " + failed.Error);
        }

        // A top-level group's row: name, one line about it, how much is downloaded. True when it is the open one.
        bool Group(int id, int symbol, string name, string about, string count)
        {
            bool open = openGroup == id;
            SetRow row = Drill(NewCard(), symbol, name, count, () =>
            {
                openGroup = openGroup == id ? Closed : id;
                RebuildWallpaper();
            });
            row.Sub = about;
            row.Down = open;
            return open;
        }

        static readonly HashSet<string> emptyTold = new HashSet<string>();
        static void Empty(string group, string reason) { if (emptyTold.Add(group + reason)) Program.Log("Wallpaper group \"" + group + "\" is empty: " + reason); }

        void DaySetGroup()
        {
            var sets = Wallpapers.DaySets;
            if (sets.Count == 0) Empty("Time of day sets", "photos\\catalog.tsv lists none");
            if (!Group(TimeGroup, RowSymbol.Clock, "Time of Day", "Photos that change with the sun", sets.Count(x => x.Ready) + " of " + sets.Count + " downloaded")) return;
            var bare = sets.SelectMany(x => x.Photos).Where(p => p.Thumb != null && !File.Exists(WpStore.Preview(p))).ToList();
            if (bare.Count > 0)
            {
                if (previewAsked.Add("Time of Day")) WpStore.LoadPreviews(bare);
                Inner(NewCard(), RowSymbol.Cloud, WpStore.LoadingPreviews ? "Loading previews..." : "Load previews", bare.Count + " small pictures", () => WpStore.LoadPreviews(bare));
            }
            bool time = Wallpapers.On && Wallpapers.Mode == 0;
            int inUse = Wallpapers.DaySetIndex;
            var grid = new SetWallGrid { Tag = "grid" };
            for (int i = 0; i < sets.Count; i++)
            {
                var files = sets[i].Photos.ToList();
                grid.Cells.Add(new SetWallGrid.Cell { Title = sets[i].Name, Thumb = SetPreview(sets[i]), Badge = sets[i].Ready ? WallBadge.None : WallBadge.Of(files) });
                storeTiles.Add(Tuple.Create(grid, i, files));
            }
            grid.Selected = time ? inUse : -1;
            grid.Asked += (n, at) => DaySetMenu(at, sets[n], time && inUse == n);
            grid.Picked += i => BeginInvoke((Action)(() =>
            {
                if (sets[i].Ready) ApplyWallpaper(() => Wallpapers.UseDaySet(i));
                else Fetch(sets[i].Photos); // all four moments
            }));
            Add(grid);
            FailureNote(sets.SelectMany(x => x.Photos));
        }

        // The downloaded clips, here whether the switch is on or not; the whole list is on the Aerial page.
        void AerialGroup()
        {
            var clips = Aerial.All.FindAll(a => a.Now == Aerial.State.Ready);
            bool on = Aerial.Wanted;
            if (clips.Count == 0) Empty("Aerial videos", "no downloaded clip in " + Aerial.Dir);
            if (!Group(AerialsGroup, RowSymbol.Play, "Aerial", on ? "Moving video wallpapers" : "Moving video wallpapers (switched off)", clips.Count + " of " + Aerial.All.Count(a => !a.Legacy || a.Now != Aerial.State.None) + " downloaded")) return;
            SetCard c = NewCard();
            if (!on) Inner(c, RowSymbol.Play, "Enable Aerial videos", "Off", () => GoTo("wallpaper-aerial", true));
            foreach (string each in Aerial.Categories.Skip(1))
            {
                int kind = Array.IndexOf(Aerial.Categories, each);
                var part = Aerial.All.Where(a => a.Category == each && (!a.Legacy || a.Now != Aerial.State.None)).ToList();
                Inner(c, RowSymbol.Scene(each), each, part.Count(a => a.Now == Aerial.State.Ready) + " of " + part.Count + " downloaded", () => { aerialCategory = kind; aerialShown = 12; GoTo("wallpaper-aerial", true); });
            }
            if (clips.Count == 0) { Note("No clip downloaded yet."); return; }
            var grid = new SetWallGrid { Tag = "grid" };
            foreach (var a in clips) grid.Cells.Add(new SetWallGrid.Cell { Title = a.Name, Thumb = AerialThumb(a), Badge = on ? WallBadge.Play : WallBadge.Off });
            grid.Selected = Wallpapers.On ? clips.FindIndex(a => Wallpapers.UsingFile(Aerial.PathOf(a))) : -1;
            grid.Asked += (n, at) => ClipMenu(at, clips[n]);
            grid.Picked += i => BeginInvoke((Action)(() =>
            {
                if (!Aerial.Wanted) { SetStatus("Enable Aerial videos first."); return; }
                ApplyWallpaper(() => Wallpapers.UseAerial(clips[i]));
            }));
            Add(grid);
        }

        // Pictures the online gallery has saved, usable without going online.
        void OnlineGroup()
        {
            string dir = Wallpapers.OnlineDir;
            var files = WpPlace.OnlineFiles().ToList();
            bool on = WpOnline.Wanted;
            if (files.Count == 0) Empty("Online gallery", "nothing downloaded into " + dir);
            if (!Group(OnlineSaved, RowSymbol.Globe, "Online Gallery", on ? "Pictures saved from Wikimedia Commons" : "Saved pictures (gallery switched off)", files.Count + " downloaded")) return;
            SetCard c = NewCard();
            Inner(c, RowSymbol.Globe, on ? "Browse the gallery" : "Enable the online gallery", on ? "" : "Off", () => GoTo("wallpaper-online", true));
            if (files.Count == 0) { Note("No picture downloaded yet."); return; }
            var grid = new SetWallGrid { Tag = "grid" };
            foreach (string file in files)
            {
                Bitmap b = null;
                lock (thumbs) thumbs.TryGetValue("online|" + file, out b);
                if (b == null) try { b = Tile(file); lock (thumbs) thumbs["online|" + file] = b; } catch (Exception ex) { Program.Log(ex); }
                string title = Path.GetFileNameWithoutExtension(file);
                int cut = title.LastIndexOf('-');
                grid.Cells.Add(new SetWallGrid.Cell { Title = cut > 0 ? title.Substring(0, cut) : title, Thumb = b, Badge = on ? WallBadge.None : WallBadge.Off });
            }
            grid.Asked += (n, at) => OnlineMenu(at, files[n]);
            grid.Picked += i => BeginInvoke((Action)(() =>
            {
                if (!WpOnline.Wanted) { SetStatus("Enable the online gallery first."); return; }
                ApplyWallpaper(() => Wallpapers.UseOnline(files[i]));
            }));
            Add(grid);
        }

        // A tile-sized copy of a picture file, filled like the desktop would.
        static Bitmap Tile(string file)
        {
            var b = new Bitmap(328, 206);
            using (var src = new Bitmap(file))
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float s = Math.Max(b.Width / (float)src.Width, b.Height / (float)src.Height);
                g.DrawImage(src, (b.Width - src.Width * s) / 2, (b.Height - src.Height * s) / 2, src.Width * s, src.Height * s);
            }
            return b;
        }

        // "Download all" / "Cancel downloads" for a group's missing photographs.
        void DownloadGroup(SetCard c, List<WpStore.Photo> photos)
        {
            var absent = photos.Where(p => !WpStore.Has(p)).ToList();
            if (absent.Count == 0) return;
            if (absent.Any(p => p.Now == WpStore.State.Downloading || p.Now == WpStore.State.Queued))
                Drill(c, RowSymbol.Cloud, "Cancel downloads", absent.Count + " left", () => WpStore.Cancel(absent));
            else Drill(c, RowSymbol.Cloud, "Download all", absent.Count + " photos, " + Megabytes(absent), () => WpStore.Start(absent));
        }

        // Rebuilds when a download starts or ends and moves the progress rings in between, while this window lives.
        void WatchStore()
        {
            if (storeTick != null) return;
            // Downloads report often and in parallel: the page is rebuilt on the next tick that finds it at rest.
            bool stale = false;
            Action changed = () => OnUi(() => stale = true);
            WpStore.Changed += changed;
            Action moved = () => { Aerial.Rescan(); changed(); };
            WpPlace.Changed += moved;
            Disposed += (s, e) => WpPlace.Changed -= moved;
            storeTick = new System.Windows.Forms.Timer { Interval = 500 };
            storeTick.Tick += (s, e) =>
            {
                if (current != "wallpaper") { stale = false; return; }
                if (stale && !Scrolling) { stale = false; BuildPage(current); return; }
                foreach (var t in storeTiles)
                {
                    if (t.Item1.IsDisposed || t.Item3.All(p => p.Now != WpStore.State.Downloading)) continue;
                    int badge = WallBadge.Of(t.Item3);
                    if (t.Item1.Cells[t.Item2].Badge != badge) { t.Item1.Cells[t.Item2].Badge = badge; t.Item1.Invalidate(); }
                }
            };
            storeTick.Start();
            Disposed += (s, e) => { WpStore.Changed -= changed; storeTick.Dispose(); };
        }

        void WallpaperOnlinePage() { OnlineSection(); statusNote = Note(""); }

        void WallpaperAerialPage() { AerialSection(); statusNote = Note(""); }

        void CreditRow(SetCard card, string name, string by, string url)
        {
            SetRow row = url == null ? Info(card, name, null) : Link(card, name, null, () => SetUi.OpenTarget(url));
            row.Sub = by;
        }

        // One credit group is open at a time. All of them open at once made a page over 40,000 px tall, which Windows
        // cannot lay out (the bottom turned black) and which is far too long to snapshot for smooth scrolling.
        string openCredits = "";

        void CreditGroup(string title, int count, Action<SetCard> fill)
        {
            if (count == 0) return;
            bool open = openCredits == title;
            SetRow row = Drill(NewCard(), RowSymbol.People, title, count + (count == 1 ? " credit" : " credits"), () => { openCredits = openCredits == title ? "" : title; RebuildWallpaper(); });
            row.Down = open;
            if (open) fill(NewCard());
        }

        void WallpaperCreditsPage()
        {
            Head("Photographers and licences");
            var daySets = WpStore.All.Where(p => p.Group == "day").Select(p => p.Set).Distinct().OrderBy(s => s).ToList(); // three groups: one list of all of them is too tall to scroll smoothly
            foreach (var group in WpStore.All.GroupBy(p => p.Group == "day" ? "Time of day " + (daySets.IndexOf(p.Set) * 3 / daySets.Count + 1) + " of 3" : "Stills: " + (string.IsNullOrEmpty(p.Set) ? "Featured" : p.Set)).OrderByDescending(g => g.Key))
            {
                var photos = group.ToList();
                CreditGroup(group.Key, photos.Count, card =>
                {
                    foreach (var p in photos)
                    {
                        int m = Array.IndexOf(new[] { "dawn", "noon", "afternoon", "night" }, p.Moment);
                        string name = m >= 0 ? p.Set + " " + Wallpapers.DayNames[m].ToLowerInvariant() : p.File.EndsWith("-dark.jpg") ? p.Title + " (dark)" : p.Title;
                        CreditRow(card, name, p.By + "  ·  " + p.Licence, p.Page);
                    }
                });
            }

            string[] saved = WpPlace.OnlineFiles().Select(f => Path.ChangeExtension(f, ".txt")).Where(File.Exists).ToArray();
            CreditGroup("Online gallery", saved.Length, card =>
            {
                foreach (string file in saved)
                {
                    // title, "Photographer: x", "Licence: name address", "Source: address" (written by WpOnline.Download)
                    string[] l = File.ReadAllLines(file);
                    if (l.Length < 4) continue;
                    string licence = l[2].Replace("Licence: ", "");
                    int cut = licence.LastIndexOf(" http", StringComparison.Ordinal);
                    if (cut > 0) licence = licence.Substring(0, cut);
                    string page = l[3].Replace("Source: ", "");
                    CreditRow(card, l[0], l[1].Replace("Photographer: ", "") + "  ·  " + licence, page.StartsWith("https://") ? page : null);
                }
            });
            if (saved.Length == 0) Note("Nothing downloaded from the online gallery yet.");

            var clips = Aerial.All.FindAll(a => a.Now == Aerial.State.Ready);
            CreditGroup("Aerial videos", clips.Count, card => { foreach (var a in clips) CreditRow(card, a.Name, a.Source + "  ·  aerial video", null); });
            Note("Aerial videos belong to Apple, Amazon, Jetson Creative and Robin Fourcade.");
            Note("Preview pictures come from aerial-videos.netlify.app.");

            Head("Licences");
            SetCard last = NewCard();
            Link(last, "Unsplash License", "unsplash.com", () => SetUi.OpenTarget("https://unsplash.com/license"));
        }

        static double previewHour = -1;

        void TimeOfDay()
        {
            int inUse = Wallpapers.DaySetIndex;
            if (inUse < 0) { Note("Download a set under Time of day sets below to use this mode."); return; }
            SetCard c = NewCard();
            Toggle(c, "Pause on battery and fullscreen", Wallpapers.PauseWanted, v => { SetCfg.SetBool("wallpaper-pause", v); Wallpapers.Sync(); });
            Field(c, "City (empty: from time zone)", Wallpapers.City, null, false, v =>
            {
                SetCfg.Set("wallpaper-city", v.Length == 0 ? null : v, false);
                BeginInvoke((Action)(() => ApplyWallpaper(() => Wallpapers.SetMode(0))));
            });
            double hour = previewHour >= 0 ? previewHour : DateTime.Now.TimeOfDay.TotalHours;
            SetRow row = null;
            row = SliderRow(c, "Preview the day  " + Clock(hour), hour / 24.0, Wallpapers.On, v =>
            {
                previewHour = Math.Min(23.99, v * 24);
                row.Label = "Preview the day  " + Clock(previewHour);
                row.Invalidate();
                Wallpapers.Preview(previewHour);
            });
            WpSun.Place place = WpSun.Current(Wallpapers.City);
            DateTime rise, noon, set;
            WpSun.Times(DateTime.Today.AddHours(12).ToUniversalTime().Date, place, out rise, out noon, out set);
            string unknown = Wallpapers.City.Length > 0 && WpSun.Find(Wallpapers.City) == null ? "\"" + Wallpapers.City + "\" isn't in the city list. " : "";
            Note(unknown + place.Name + ": sunrise " + rise.ToLocalTime().ToString("HH:mm") + ", noon " + noon.ToLocalTime().ToString("HH:mm") + ", sunset " + set.ToLocalTime().ToString("HH:mm") + ".");
        }

        static string Clock(double hour) { return DateTime.Today.AddHours(hour).ToString("HH:mm"); }

        void ApplyWallpaper(Func<bool> apply)
        {
            SetStatus("Setting the wallpaper...");
            System.Threading.Tasks.Task.Run(() =>
            {
                bool ok = false;
                try { ok = apply(); } catch (Exception ex) { Program.Log(ex); }
                OnUi(() =>
                {
                    if (!current.StartsWith("wallpaper")) return;
                    BuildPage(current);
                    if (!ok) SetStatus("Couldn't set the wallpaper. Download a picture first, or Windows refused it.");
                });
            });
        }
    }
}
