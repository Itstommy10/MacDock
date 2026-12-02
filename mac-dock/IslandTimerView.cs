// The Island's timer view (Mode.Timer): hovering the compact timer opens the running view, the round timer button on the
// quick-start row opens the minute ruler. Drag or scroll the ruler to slide it. Content blurs and scales with the pill.

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace MacDock
{
    sealed partial class IslandForm
    {
        const float PanelCorner = 34;
        const double TimerZeta = 1.0, TimerHop = 0.26; // no overshoot; the pause as a pill between ruler and countdown

        float corner = PanelCorner;          // the shell's largest corner radius, eased between the panel's and the timer's
        bool timerShape;                     // the timer view is open, or still closing
        bool tvRuler, tvEntered, rulerDrag, rulerWheel;
        double tvSince, tvHopUntil, rulerTarget = 15, rulerGlow, rulerDragX, rulerDragFrom, rulerLastX, rulerLastT, rulerWheelT;
        Spring rulerPos = new Spring(15);
        readonly TimerArt.Roller tvTime = new TimerArt.Roller();
        int tvHot = -1;
        Bitmap tvLayer;
        bool tvSlid;                         // the ruler has been moved: its edge turns orange
        float tvEdge;

        bool TimerEdged { get { return timerShape && (mode == Mode.Timer || mode == Mode.Idle) || mode == Mode.Idle && compact == Compact.Timer; } }

        void DrawTimerEdge(Graphics g, RectangleF pill, float radius)
        {
            float open = (float)Math.Max(0, Math.Min(1, (pill.Height - IdleH) / Math.Max(1, TimerArt.RunH - IdleH)));
            Color full = tvRuler ? TimerArt.Blend(TimerArt.EdgeRuler, TimerArt.EdgeSlid, tvEdge) : TimerArt.EdgeRunning;
            Color c = timerShape ? TimerArt.Blend(TimerArt.EdgeCompact, full, open) : TimerArt.EdgeCompact;
            // the same share of the height on the small pill, never thinner than a screen pixel
            float width = Math.Max(1.1f / IslandCfg.Scale, TimerArt.EdgeWidth * Math.Min(1, pill.Height / 39f));
            TimerArt.Edge(g, pill, radius, width, c);
        }

        float TimerViewH { get { return tvRuler ? TimerArt.RulerH : TimerArt.RunH; } }
        bool TimerHopping { get { return IslandTime.Now < tvHopUntil; } }

        void OpenTimerRuler()
        {
            tvRuler = true; tvEntered = false; tvHopUntil = 0; tvSince = IslandTime.Now;
            rulerDrag = rulerWheel = false; rulerGlow = 0; tvSlid = false; tvEdge = 0;
            rulerPos.Snap(rulerTarget);
            tvTime.Text = tvTime.Old = "";
            tvTime.Set((int)rulerTarget + ":00", IslandTime.Now);
            mode = Mode.Timer; timerShape = true; lastHover = DateTime.Now;
        }

        void OpenTimerRunning()
        {
            tvRuler = false; tvEntered = true; tvHopUntil = 0; tvSince = IslandTime.Now;
            tvTime.Text = tvTime.Old = "";
            tvTime.Set(Clock(TimerRemain), IslandTime.Now);
            mode = Mode.Timer; timerShape = true;
        }

        void CloseTimerView()
        {
            mode = Mode.Idle; rulerDrag = false; tvHopUntil = 0;
            lastFeatureTick = DateTime.MinValue; // the compact pill picks up the new state at once
        }

        // The Control Center Timer tile: the ruler, or the countdown if one is running. With the Island or its timers
        // switched off, Windows' Clock opens as before.
        public static void OpenTimerFromTile()
        {
            if (!Enabled || !IslandCfg.TimerOn || live == null || live.IsDisposed)
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-clock:") { UseShellExecute = true }); }
                catch (Exception e) { Program.Log("Timer tile: " + e.Message); }
                return;
            }
            var wait = new System.Windows.Forms.Timer { Interval = 250 }; // after the Control Center has closed
            wait.Tick += (s, e) =>
            {
                wait.Dispose();
                IslandForm f = live;
                if (f == null || f.IsDisposed) return;
                f.ClosePanel();
                if (Tm.Active) f.OpenTimerRunning(); else f.OpenTimerRuler();
                // The pointer is still at the Control Center: leave time to reach the Island.
                f.tvEntered = false; f.tvSince = IslandTime.Now + 2; f.gestureShut = false;
                f.Wake();
            };
            wait.Start();
        }

        // From Step: leaving, or the timer ending elsewhere (a desktop widget, the panel), closes the view.
        void TimerViewMode(bool hover, DateTime now)
        {
            if (hover) tvEntered = true;
            if (rulerDrag && (Control.MouseButtons & MouseButtons.Left) == 0) ReleaseRuler();
            if (!IslandCfg.TimerOn || !tvRuler && !Tm.Active) { gestureShut = hover; CloseTimerView(); }
            else if (!hover && !rulerDrag && (now - lastHover).TotalSeconds > 0.3 && (tvEntered || IslandTime.Now - tvSince > 4)) CloseTimerView();
        }

        void TimerViewTarget()
        {
            if (TimerHopping) { targetW = IdleH * 4.05; targetH = IdleH; }
            else { targetW = TimerArt.W; targetH = TimerViewH; }
        }

        // Once per frame. True while anything in the view is moving.
        bool StepTimerView(double dt)
        {
            float want = timerShape && (mode == Mode.Timer || mode == Mode.Idle) ? TimerArt.Corner : PanelCorner;
            bool busy = false;
            if (Math.Abs(corner - want) > 0.2f) { corner += (want - corner) * (float)(1 - Math.Exp(-14 * dt)); busy = true; }
            else corner = want;
            if (timerShape && mode != Mode.Timer && springH.IsSettled(targetH, 0.3)) { timerShape = false; DropTimerLayer(); busy = true; }
            if (mode != Mode.Timer) return busy;
            double now = IslandTime.Now;
            if (tvHopUntil > 0)
            {
                busy = true;
                lastHover = DateTime.Now;
                if (!TimerHopping) { tvHopUntil = 0; tvRuler = false; tvEntered = false; tvSince = now; tvTime.Text = tvTime.Old = ""; tvTime.Set(Clock(TimerRemain), now); }
            }
            if (tvRuler)
            {
                if (rulerWheel && now - rulerWheelT > 0.13) { rulerWheel = false; rulerTarget = RulerSnap(rulerTarget); }
                if (!rulerDrag)
                {
                    if (!rulerPos.IsSettled(rulerTarget, 0.004)) { rulerPos.Step(rulerTarget, 17, 1.0, dt); busy = true; }
                    else rulerPos.Snap(rulerTarget);
                }
                bool sliding = rulerDrag || rulerWheel || Math.Abs(rulerPos.Velocity) > 1.2;
                tvSlid |= sliding;
                if (tvSlid && tvEdge < 1) { tvEdge = Math.Min(1, tvEdge + (float)dt * 5); busy = true; }
                double glow = sliding ? 1 : 0;
                if (Math.Abs(rulerGlow - glow) > 0.02) { rulerGlow += (glow - rulerGlow) * (1 - Math.Exp(-(sliding ? 22 : 6) * dt)); busy = true; }
                else rulerGlow = glow;
                if (tvHopUntil == 0)
                {
                    string t = (int)Math.Max(0, Math.Min(TimerArt.MaxMinutes, Math.Round(rulerPos.Value))) + ":00";
                    tvTime.Text = t; tvTime.Old = ""; tvTime.Since = -10; // follows the finger exactly
                }
                busy |= rulerDrag || rulerWheel;
            }
            else tvTime.Set(Clock(TimerRemain), now);
            int hot = TimerViewHot(PointToClient(Cursor.Position));
            if (hot != tvHot) { tvHot = hot; dragDirty = true; }
            return busy || tvTime.Busy(now - 0.05); // one more frame after the roll, drawn at rest
        }

        double RulerSnap(double v) { return Math.Max(1, Math.Min(TimerArt.MaxMinutes, Math.Round(v))); }

        // Where the view sits at rest, in drawing units.
        PointF TimerOrigin { get { return new PointF((float)Math.Round((CanvasW - TimerArt.W) / 2f), TopY + IdleYOffAt(TimerViewH)); } }
        float IdleYOffAt(double h) { float open = (float)Math.Max(0, Math.Min(1, (h - IdleH) / 60.0)); float s = IslandCfg.Scale; return (float)(Math.Round(Math.Max(0, (TopBar.BarHeight - 1 - IdleH * s) / 2.0) * (1 - open)) / s); }

        static Rectangle At(PointF o, RectangleF r) { return Rectangle.Round(new RectangleF(o.X + r.X, o.Y + r.Y, r.Width, r.Height)); }

        int TimerViewHot(Point screen)
        {
            float s = IslandCfg.Scale;
            var p = new Point((int)(screen.X / s), (int)(screen.Y / s));
            PointF o = TimerOrigin;
            if (tvRuler) return At(o, TimerArt.StartButton).Contains(p) ? 0 : -1;
            return At(o, TimerArt.PauseButton).Contains(p) ? 0 : At(o, TimerArt.CancelButton).Contains(p) ? 1 : -1;
        }

        // The view inside the moving pill: sharp and clickable at rest; scaled to the pill and blurred while it morphs.
        void DrawTimerView(Graphics g, RectangleF pill, float us)
        {
            float h = TimerViewH;
            float open = (float)Math.Max(0, Math.Min(1, (pill.Height - IdleH) / Math.Max(1, h - IdleH)));
            if (open < 0.04f) return;
            bool rest = mode == Mode.Timer && !TimerHopping && Math.Abs(pill.Height - h) < 1.2f && Math.Abs(pill.Width - TimerArt.W) < 2.5f;
            var state = g.Save();
            using (GraphicsPath clip = Continuous(RectangleF.Inflate(pill, -0.5f, -0.5f), Math.Min(pill.Height / 2f, corner)))
                g.SetClip(clip, CombineMode.Intersect);
            if (rest)
            {
                PointF o = TimerOrigin;
                g.TranslateTransform(o.X, o.Y);
                PaintTimerView(g);
                if (tvRuler) hits.Add(new Hit { Rect = At(o, TimerArt.StartButton), Click = StartFromRuler });
                else
                {
                    hits.Add(new Hit { Rect = At(o, TimerArt.PauseButton), Click = TimerPause });
                    hits.Add(new Hit { Rect = At(o, TimerArt.CancelButton), Click = () => { TimerCancel(); gestureShut = true; CloseTimerView(); } });
                }
            }
            else
            {
                // Rendering small and stretching back is the blur: it clears as the pill reaches its size.
                float sharp = Math.Max(0, Math.Min(1, (open - 0.35f) / 0.65f));
                float k = us * (0.13f + 0.87f * sharp * sharp);
                int bw = Math.Max(1, (int)Math.Ceiling(TimerArt.W * k)), bh = Math.Max(1, (int)Math.Ceiling(h * k));
                int cw = (int)Math.Ceiling(TimerArt.W * us) + 1, ch = (int)Math.Ceiling(TimerArt.RulerH * us) + 1;
                if (tvLayer == null || tvLayer.Width != cw || tvLayer.Height != ch) { DropTimerLayer(); tvLayer = new Bitmap(cw, ch, PixelFormat.Format32bppPArgb); }
                using (Graphics lg = Graphics.FromImage(tvLayer))
                {
                    lg.Clear(Color.Black);
                    lg.ScaleTransform(k, k);
                    lg.SmoothingMode = SmoothingMode.AntiAlias;
                    PaintTimerView(lg);
                }
                float fade = Math.Max(0, Math.Min(1, (open - 0.12f) / 0.8f));
                var dest = new[] { new PointF(pill.Left, pill.Top), new PointF(pill.Right, pill.Top), new PointF(pill.Left, pill.Bottom) };
                using (var ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(new ColorMatrix { Matrix33 = fade });
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(tvLayer, dest, new RectangleF(0, 0, TimerArt.W * k, h * k), GraphicsUnit.Pixel, ia);
                }
            }
            g.Restore(state);
        }

        void PaintTimerView(Graphics g)
        {
            if (tvRuler) TimerArt.Ruler(g, (float)rulerPos.Value, (float)rulerGlow, tvTime, IslandTime.Now, tvHot == 0);
            else TimerArt.Running(g, tvTime, timerPaused, tvHot, IslandTime.Now);
        }

        void DropTimerLayer()
        {
            if (tvLayer == null) return;
            tvLayer.Dispose();
            tvLayer = null;
        }

        void StartFromRuler()
        {
            rulerTarget = RulerSnap(rulerPos.Value);
            TimerStart((int)rulerTarget);
            tvHopUntil = IslandTime.Now + TimerHop;
            lastFeatureTick = DateTime.MinValue;
        }

        // ---------- sliding the ruler ----------

        bool TimerViewMouseDown(MouseEventArgs e)
        {
            if (mode != Mode.Timer) return false;
            PointF o = TimerOrigin;
            if (tvRuler && !TimerHopping && At(o, new RectangleF(0, 28, TimerArt.W, 86)).Contains(e.Location))
            {
                rulerDrag = true; rulerWheel = false;
                rulerDragX = rulerLastX = e.X; rulerDragFrom = rulerPos.Value; rulerLastT = IslandTime.Now;
                rulerPos.Velocity = 0;
                Wake();
            }
            return true;
        }

        bool TimerViewMouseMove(MouseEventArgs e)
        {
            if (mode != Mode.Timer) return false;
            if (rulerDrag)
            {
                double now = IslandTime.Now, secs = now - rulerLastT;
                double v = Math.Max(0, Math.Min(TimerArt.MaxMinutes, rulerDragFrom - (e.X - rulerDragX) / TimerArt.Pitch));
                if (secs > 0.004)
                {
                    rulerPos.Velocity = rulerPos.Velocity * 0.4 - (e.X - rulerLastX) / TimerArt.Pitch / secs * 0.6;
                    rulerLastT = now; rulerLastX = e.X;
                }
                rulerPos.Value = v;
                lastHover = DateTime.Now;
                StartFrames();
            }
            else if (TimerViewHot(PointToClient(Cursor.Position)) != tvHot) Wake();
            return true;
        }

        // Let go: the ruler coasts on and settles on a whole minute.
        void ReleaseRuler()
        {
            rulerDrag = false;
            double v = IslandTime.Now - rulerLastT > 0.08 ? 0 : Math.Max(-120, Math.Min(120, rulerPos.Velocity));
            rulerPos.Velocity = v;
            rulerTarget = RulerSnap(rulerPos.Value + v * 0.14);
            Wake();
        }

        bool TimerViewMouseUp(MouseEventArgs e)
        {
            if (mode != Mode.Timer) return false;
            if (!rulerDrag) return false; // buttons and the empty card go through the ordinary click path
            ReleaseRuler();
            return true;
        }

        // Wheel and two-finger swipes slide the ruler, either direction.
        bool TimerWheel(ref Message m)
        {
            if (mode != Mode.Timer || !tvRuler || TimerHopping || (m.Msg != 0x020A && m.Msg != 0x020E)) return false;
            int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            if (delta == 0) return true;
            lastHover = DateTime.Now; tvEntered = true;
            if (Math.Abs(delta) % 120 == 0) rulerTarget = RulerSnap(rulerTarget + delta / 120);
            else
            {
                rulerTarget = Math.Max(1, Math.Min(TimerArt.MaxMinutes, rulerTarget + delta / 40.0));
                rulerWheel = true; rulerWheelT = IslandTime.Now;
            }
            Wake();
            return true;
        }

        // ---------- test: "timer" in scratch\island.trigger ----------
        // Opens the ruler, slides it, starts, pauses, closes and reopens, saving pictures. Skipped while a timer is running.

        double tvTestStart = -1, tvTestLength;
        int tvTestStep;

        void StartTimerTest(double now)
        {
            if (Tm.Active || !IslandCfg.TimerOn) { Program.Log("island timer test: skipped (a timer is active or timers are off)"); return; }
            tvTestStart = now; tvTestStep = 0; tvTestLength = Tm.Length;
            OpenTimerRuler(); Wake();
        }

        bool TimerTestTick(double now)
        {
            if (tvTestStart < 0) return false;
            double t = now - tvTestStart;
            if (mode == Mode.Timer) lastHover = DateTime.Now.AddSeconds(2);
            StartFrames();
            double[] at = { 0.12, 1.2, 1.35, 2.4, 2.5, 2.62, 3.6, 4.0, 4.2, 4.35, 5.4, 5.55, 6.6 };
            if (tvTestStep >= at.Length || t < at[tvTestStep]) return true;
            DemoShot("timer" + tvTestStep.ToString("00"));
            Program.Log("island timer test " + tvTestStep + ": " + mode + " " + (int)curW + "x" + (int)curH + " timer " + (Tm.Active ? Clock(TimerRemain) : "off"));
            switch (tvTestStep)
            {
                case 1: rulerTarget = 40; Wake(); break;
                case 3: StartFromRuler(); break;
                case 6: TimerPause(); Wake(); break;
                case 7: gestureShut = true; CloseTimerView(); Wake(); break;
                case 10: OpenTimerRunning(); lastHover = DateTime.Now.AddSeconds(2); Wake(); break;
                case 12: TimerCancel(); Tm.Length = tvTestLength; CloseTimerView(); Wake(); rulerTarget = 15; tvTestStart = -1; return true;
            }
            tvTestStep++;
            return true;
        }

        // The quick-start row's round timer button.
        void TimerRulerButton(Graphics g, float cx, float cy, int alpha)
        {
            float d = 22 * Ds;
            var r = new Rectangle((int)(cx - d / 2), (int)(cy - d / 2), (int)d, (int)d);
            hits.Add(new Hit { Rect = r, Click = OpenTimerRuler });
            bool hot = !PressFx.On && r.Contains(PointToClient(Cursor.Position));
            using (var b = new SolidBrush(A(Color.FromArgb(hot ? 120 : 70, TimerArt.Orange), alpha))) g.FillEllipse(b, r);
            TimerArt.Dial(g, r.Left + r.Width / 2f, r.Top + r.Height / 2f, 12 * Ds, 1, A(TimerArt.Orange, alpha));
        }
    }
}
