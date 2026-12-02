// The weather UI: the island card and its expanded view, the dock widget and its popover, the Settings section, and
// "MacDock.exe --weather-shot <folder>", which fetches once and saves pictures of all of them without changing settings.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace MacDock
{
    sealed partial class IslandForm
    {
        // The Smart Stack card; with the stack off, the weather section of the panel.
        void DrawWeather(Graphics g, RectangleF pill, float y, Brush white, Brush gray, int alpha)
        {
            WeatherFeed.Ensure();
            var card = inTile ? new RectangleF(pill.Left + 4, pill.Top + y - 2 * Ds, pill.Width - 8, WeatherRowH + 4 * Ds)
                              : new RectangleF(pill.Left + 12, pill.Top + y + 2, pill.Width - 24, WeatherRowH - 4);
            WxArt.Card(g, card, Ds, inTile ? IslandTheme.CardRadius : 13, alpha);
        }

        static void DrawWeatherIcon(Graphics g, int code, bool day, float cx, float cy, float scale, int alpha)
        {
            IslandSharp.Run(g, cx, cy, 34 * scale, Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), Color.White), (o, x, y, k) => WxArt.Icon(o, code, day, x, y, scale, 255));
        }

        internal sealed class WeatherView : SheetView
        {
            public override string Title { get { return "Weather"; } }
            public override string Symbol { get { return "sunrise"; } }
            public override Color Tint { get { return SysTeal; } }
            public override int RefreshMs { get { return 1000; } }
            public override void Opened() { WeatherFeed.Ensure(); }

            public override void Backdrop(Graphics g, GraphicsPath shape, RectangleF r, int a)
            {
                WxData d = WeatherFeed.NetOn ? WeatherFeed.Data : null;
                if (d != null) WxArt.FillSky(g, shape, r, d, a);
            }

            public override void Draw(Graphics g, RectangleF p, int a)
            {
                float s = S.Ds;
                WeatherFeed.Ensure();
                WxData d = WeatherFeed.NetOn ? WeatherFeed.Data : null;
                if (d == null)
                {
                    S.Empty(g, p, WeatherFeed.Status, a);
                    float bw = 150 * s;
                    var b = new RectangleF(p.Left + (p.Width - bw) / 2, p.Top + p.Height / 2, bw, 32 * s);
                    if (!WeatherFeed.NetOn) S.Button(g, b, "Open Settings", SysTeal, a, () => S.CloseThen(() => SettingsForm.ShowSettings("island-internet")));
                    else if (WeatherFeed.Failed) S.Button(g, b, "Try again", SysTeal, a, () => { WeatherFeed.Poke(); S.Changed(); });
                    return;
                }
                var area = new RectangleF(p.Left + 2, p.Top, p.Width - 4, p.Height - 10 * s);
                var state = g.Save();
                g.SetClip(area, CombineMode.Intersect);
                RectangleF refresh;
                float used = WxArt.Page(g, d, p.Left + 16, p.Top - S.Scroll, p.Width - 32, s, a, true, out refresh);
                S.ScrollLimit(used - area.Height);
                g.Restore(state);
                RectangleF tap = RectangleF.Intersect(refresh, area);
                if (!tap.IsEmpty) S.AddHit(Rectangle.Round(tap), () => { WeatherFeed.Poke(); S.Changed(); });
            }
        }
    }

    // ===================================================================== Dock widget
    sealed class WeatherWidget : MoreWidget
    {
        public override string Id { get { return "weather"; } }
        public override string Name { get { return "Weather"; } }
        public override string Desc { get { return "Conditions, hourly and 7-day forecast (Open-Meteo). Needs internet features and Fetch weather (Settings > Island Internet)."; } }
        public override string Category { get { return "Information"; } }
        public override bool HasPanel { get { return false; } }     // it has its own popover

        public override void Tick() { if (!Fullscreen.Active) WeatherFeed.Ensure(); }

        public override string Sig()
        {
            Weather w = WeatherFeed.Current;
            if (w == null) return WeatherFeed.NetOn ? "wait" : "off";
            return w.Temp + "|" + w.Code + "|" + w.Day + "|" + w.High + "|" + w.Low;
        }

        public override void DrawTile(Graphics g, int s)
        {
            using (var face = Face(s)) WxArt.Tile(g, s, face);
        }

        public override bool Click() { WeatherPopover.Toggle(Widgets.LastAnchor); return true; }
    }

    // The panel above the dock. Never takes focus; closes on a click elsewhere, scrolls with the wheel.
    sealed class WeatherPopover : Form
    {
        static WeatherPopover open;
        static DateTime closedAt = DateTime.MinValue;

        readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer { Interval = 1000 }, poll = new System.Windows.Forms.Timer { Interval = 40 };
        readonly float sc;
        float scroll, limit;
        Rectangle footer, button;

        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80 | 0x8; return cp; } }
        protected override bool ShowWithoutActivation { get { return true; } }

        public static void Toggle(Point anchor)
        {
            if (open != null && !open.IsDisposed) { open.Close(); return; }
            if ((DateTime.UtcNow - closedAt).TotalMilliseconds < 300) return; // the press that closed it was this click
            WeatherFeed.Ensure();
            float s;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) s = Math.Max(1f, g.DpiX / 96f);
            open = new WeatherPopover(s);
            Screen scr = Screen.FromPoint(anchor);
            int w = (int)(360 * s), h = Math.Min((int)(560 * s), anchor.Y - scr.WorkingArea.Top - (int)(16 * s));
            int left = Math.Max(scr.WorkingArea.Left + 8, Math.Min(scr.WorkingArea.Right - w - 8, anchor.X - w / 2));
            open.Bounds = new Rectangle(left, anchor.Y - (int)(8 * s) - h, w, h);
            using (var p = IslandForm.Continuous(new RectangleF(0, 0, w, h), 20 * s)) open.Region = new Region(p);
            open.Show();
        }

        WeatherPopover(float scale)
        {
            sc = scale;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            refresh.Tick += (s, e) => { WeatherFeed.Ensure(); Invalidate(); };
            refresh.Start();
            poll.Tick += (s, e) => { if (Control.MouseButtons != MouseButtons.None && !Bounds.Contains(Cursor.Position)) Close(); };
            poll.Start();
        }

        PressFx fx;
        PressFx Fx
        {
            get
            {
                if (fx == null)
                {
                    fx = new PressFx(this, p => button.Contains(Point.Round(p)) ? button : footer.Contains(Point.Round(p)) ? footer : (RectangleF?)null, Invalidate) { AlwaysHand = true };
                    Disposed += (s, e) => fx.Dispose();
                }
                return fx;
            }
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Fx.Move(e.Location); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) Fx.Down(e.Location); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Fx.Leave(); }

        protected override void OnPaint(PaintEventArgs e) { Fx.Paint(e, ClientSize, g => Paint(g, new RectangleF(0, 0, Width, Height))); }

        new void Paint(Graphics g, RectangleF r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            WxData d = WeatherFeed.NetOn ? WeatherFeed.Data : null;
            using (var p = new GraphicsPath()) { p.AddRectangle(r); WxArt.FillSky(g, p, r, d, 255); }
            footer = button = Rectangle.Empty;
            if (d == null)
            {
                WxArt.Icon(g, 2, true, r.Width / 2, r.Height / 2 - 70 * sc, 2.6f * sc, 255);
                WxArt.Text(g, WeatherFeed.Status, 14 * sc, true, Color.White, 12 * sc, r.Height / 2 - 24 * sc, r.Width - 24 * sc, 24 * sc, StringAlignment.Center);
                if (!WeatherFeed.NetOn || WeatherFeed.Failed)
                {
                    var b = new RectangleF((r.Width - 150 * sc) / 2, r.Height / 2 + 14 * sc, 150 * sc, 32 * sc);
                    using (var p = IslandForm.Continuous(b, 16 * sc)) using (var fill = new SolidBrush(Color.FromArgb(60, 255, 255, 255))) g.FillPath(fill, p);
                    WxArt.Text(g, WeatherFeed.NetOn ? "Try again" : "Open Settings", 13 * sc, true, Color.White, b.X, b.Y, b.Width, b.Height, StringAlignment.Center);
                    button = Rectangle.Round(b);
                }
                return;
            }
            RectangleF foot;
            float used = WxArt.Page(g, d, 14 * sc, 12 * sc - scroll, r.Width - 28 * sc, sc, 255, false, out foot);
            limit = Math.Max(0, used + 14 * sc - r.Height);
            footer = Rectangle.Round(foot);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            scroll = Math.Max(0, Math.Min(limit, scroll - e.Delta / 120f * 48 * sc));
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Fx.Up();
            if (e.Button != MouseButtons.Left) return;
            if (button.Contains(e.Location) && !WeatherFeed.NetOn) { Close(); SettingsForm.ShowSettings("island-internet"); }
            else if (button.Contains(e.Location) || footer.Contains(e.Location)) { WeatherFeed.Poke(); Invalidate(); }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            refresh.Dispose(); poll.Dispose();
            if (open == this) { open = null; closedAt = DateTime.UtcNow; }
            base.OnFormClosed(e);
        }

        public static void Save(string file, float s, float scrolled)
        {
            using (var f = new WeatherPopover(s))
            using (var bmp = new Bitmap((int)(360 * s), (int)(560 * s)))
            {
                f.scroll = scrolled;
                using (Graphics g = Graphics.FromImage(bmp)) f.Paint(g, new RectangleF(0, 0, bmp.Width, bmp.Height));
                bmp.Save(file, ImageFormat.Png);
            }
        }
    }

    // ===================================================================== Settings
    sealed partial class SettingsForm
    {
        static List<string[]> cityHits;
        static string cityStatus;

        void WeatherSettings()
        {
            SetCard c = NewCard();
            HubToggle(c, "Weather card in the island", "island-weather", true);
            HubToggle(c, "Show weather in the idle island", "island-weather-idle", true);
            WxPlace at = WeatherFeed.Where();
            Info(c, "Location", Typography.Safe(at.Name) + (!at.Auto ? "" : at.FromWin ? " (from Windows location)" : at.FromIp ? " (from internet connection, may be your provider's city)" : " (from time zone)"));
            Field(c, "Search city", "", null, false, SearchCity);
            if (cityHits != null)
                foreach (string[] each in cityHits)
                {
                    string[] hit = each;
                    Link(c, Typography.Safe(hit[0] + ", " + hit[1]), "Use", () =>
                    {
                        SetCfg.Set("weather-place", hit[0] + "|" + hit[2] + "|" + hit[3], true);
                        cityHits = null; cityStatus = null; WeatherFeed.Ensure(); BuildPage(current);
                    });
                }
            if (!at.Auto) Link(c, "Use automatic location", null, () => { SetCfg.Set("weather-place", null, true); SetCfg.Set("island-city", null, true); BuildPage(current); });
            Link(c, "Refresh location and weather", null, () => { WeatherFeed.Poke(); BuildPage(current); });
            PickerRow(c, "Temperature", new[] { "Celsius (°C)", "Fahrenheit (°F)" }, WeatherFeed.Fahrenheit ? 1 : 0, i => { SetCfg.Set("weather-temp", i == 1 ? "f" : "c", true); return true; }, "Couldn't change the temperature unit.");
            ChoiceRow(c, "Wind speed", "weather-wind", new[] { "kmh", "mph" }, new[] { "km/h", "mph" });
            ChoiceRow(c, "Time format", "weather-clock", new[] { "auto", "12", "24" }, new[] { "Windows region", "12-hour", "24-hour" });
            Field(c, "World clock cities", SetCfg.Get("island-worldclock") ?? "London, New York, Tokyo", null, false, v => SetCfg.Set("island-worldclock", v.Length == 0 ? null : v, true));
            if (cityStatus != null) Note(cityStatus);
            Note("Forecasts come from Open-Meteo and need internet features.");
        }

        void SearchCity(string name)
        {
            cityHits = null;
            if (name.Length == 0) return;
            if (!WeatherFeed.NetOn) { cityStatus = "Turn on internet features and Fetch weather to search."; BuildPage(current); return; }
            cityStatus = "Searching…"; BuildPage(current);
            ThreadPool.QueueUserWorkItem(o =>
            {
                List<string[]> found = null;
                string status = null;
                try { found = WeatherFeed.Search(name); if (found.Count == 0) status = "No city found."; }
                catch (Exception e) { Program.Log(e); status = "Could not reach Open-Meteo."; }
                try { BeginInvoke((Action)(() => { cityHits = found; cityStatus = status; if (!IsDisposed) BuildPage(current); })); }
                catch (InvalidOperationException) { } // Settings was closed meanwhile
            });
        }
    }

    // ===================================================================== picture check
    static class WeatherShot
    {
        public static int Run(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                const float s = 1.25f;
                Card(Path.Combine(dir, "card-off.png"), s);
                WeatherPopover.Save(Path.Combine(dir, "popover-off.png"), s, 0);
                var time = Stopwatch.StartNew();
                WxData d = WeatherFeed.Fetch(WeatherFeed.Where());
                if (d == null) { File.WriteAllText(Path.Combine(dir, "result.txt"), "city not found"); return 2; }
                File.WriteAllText(Path.Combine(dir, "result.txt"), "fetched " + d.Place + " in " + time.ElapsedMilliseconds + " ms: " + d.Temp + " C, code " + d.Code + ", " + d.HTime.Length + " hours, " + d.DTime.Length + " days, AQI " + d.Aqi + ", UV " + d.Uv);
                WeatherFeed.Test = d;
                Card(Path.Combine(dir, "card.png"), s);
                using (var tile = new Bitmap(128, 128, PixelFormat.Format32bppPArgb))
                {
                    using (Graphics g = Graphics.FromImage(tile)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit; new WeatherWidget().DrawTile(g, 128); }
                    tile.Save(Path.Combine(dir, "tile.png"), ImageFormat.Png);
                }
                WeatherPopover.Save(Path.Combine(dir, "popover.png"), s, 0);
                WeatherPopover.Save(Path.Combine(dir, "popover-scrolled.png"), s, 520 * s);
                IslandSheet.SaveOne("weather", Path.Combine(dir, "expanded.png"), s);
                int[] codes = { 0, 2, 3, 45, 61, 73, 95 };
                using (var sheet = new Bitmap(codes.Length * 80, 160))
                {
                    using (Graphics g = Graphics.FromImage(sheet))
                    {
                        g.Clear(Color.FromArgb(40, 80, 130));
                        for (int i = 0; i < codes.Length; i++) { WxArt.Icon(g, codes[i], true, i * 80 + 40, 40, 2.4f, 255); WxArt.Icon(g, codes[i], false, i * 80 + 40, 120, 2.4f, 255); }
                    }
                    sheet.Save(Path.Combine(dir, "icons.png"), ImageFormat.Png);
                }
                return 0;
            }
            catch (Exception e) { File.WriteAllText(Path.Combine(dir, "result.txt"), e.ToString()); return 1; }
        }

        static void Card(string file, float s)
        {
            float w = 420 - 2 * IslandTheme.CardInset, h = (int)(IslandCfg.CardHeight * s);
            using (var bmp = new Bitmap((int)(w + 20), (int)h + 20))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Black);
                    WxArt.Card(g, new RectangleF(10, 10, w, h), s, IslandTheme.CardRadius, 255);
                }
                bmp.Save(file, ImageFormat.Png);
            }
        }
    }
}
