// Three-finger drag, as on macOS: moving three fingers holds the left button and moves the pointer; lifting lets go.
// While it is switched on, swipes need four fingers.
//
// The button must never stay down: it is released when the fingers lift (after the chosen delay), a fourth finger lands,
// the pad is clicked or goes quiet for
// half a second (watched by a thread-pool timer, independent of the touchpad thread), and when MacDock exits or crashes.

using System;
using System.Collections.Generic;

namespace MacDock
{
    sealed class ThreeFingerDrag
    {
        const double Landing = 0.07;   // seconds three fingers must rest down, so a fourth finger has time to arrive
        public double Slack = 0.02;    // pad heights before a drag starts (a three-finger tap does nothing)
        public double Hold;            // seconds the button stays down after lifting, to reposition the fingers and carry on
        double liftedAt;               // when fingers lifted during a held drag; 0 while they are down
        const double PixelsPerPad = 750;
        public const double Quiet = 1.5;   // no reports at all for this long: the fingers are gone
        const double Dropout = 0.25;       // a count that dips below three for less than this is jitter, not a lift
        double Grace { get { return Math.Max(Hold, Dropout); } }

        readonly Action<bool> button;  // true: press, false: release
        readonly Action<int, int> move;
        readonly object gate = new object();
        bool down, spent, watching;
        double since, lastAt, startX, startY, x, y, restX, restY, speed, movedAt;

        public double Speed = 1;
        public bool Enabled;
        public bool Dragging { get { return down; } }

        public ThreeFingerDrag(Action<bool> button, Action<int, int> move) { this.button = button; this.move = move; }

        public void Frame(IList<Finger> f, double now)
        {
            lock (gate)
            {
                if (liftedAt > 0 ? now - liftedAt > Grace : now - lastAt > Quiet) Stop(false);
                lastAt = now;
                int n = f.Count;
                if (down && n < 3 && (n > 0 || Hold > 0))
                {
                    if (liftedAt == 0) liftedAt = now;
                    spent = false;
                    return;
                }
                if (n == 0) { Stop(false); return; }
                if (spent) return;
                if (n != 3)
                {
                    // Fewer than three before anything happened: still landing. Otherwise this touch is over.
                    if (down || n > 3 || watching) Stop(true);
                    return;
                }
                double cx = (f[0].X + f[1].X + f[2].X) / 3, cy = (f[0].Y + f[1].Y + f[2].Y) / 3;
                if (liftedAt > 0) { liftedAt = 0; x = cx; y = cy; speed = 0; movedAt = now; return; } // back within the delay: carry on from here
                if (!watching) { watching = true; since = now; startX = x = cx; startY = y = cy; restX = restY = 0; return; }
                if (!down)
                {
                    double dx = cx - startX, dy = cy - startY;
                    if (now - since < Landing || dx * dx + dy * dy < Slack * Slack) return;
                    down = true; x = startX; y = startY; speed = 0; movedAt = since; // the travel that started the drag counts too
                    button(true);
                    Glide(cx, cy, now);
                    Emit();
                    return;
                }
                Glide(cx, cy, now);
                Emit();
            }
        }

        void Emit()
        {
            int mx = (int)restX, my = (int)restY;
            if (mx != 0 || my != 0) { restX -= mx; restY -= my; move(mx, my); }
        }

        // Smooths the fingers' position and turns it into pointer travel the way macOS feels: a filter that is strong when
        // the fingers are slow (no jitter) and light when they are fast (no lag), and more travel the faster they move.
        void Glide(double cx, double cy, double now)
        {
            double dt = Math.Max(0.004, Math.Min(0.05, now - movedAt));
            movedAt = now;
            double raw = Math.Sqrt((cx - x) * (cx - x) + (cy - y) * (cy - y)) / dt;
            speed += (raw - speed) * Alpha(4, dt);
            double a = Alpha(5 + 30 * speed, dt), dx = (cx - x) * a, dy = (cy - y) * a;
            x += dx; y += dy; // what the filter holds back is carried into the next frames, so no travel is lost
            double gain = 0.7 + 2.0 * speed * speed / (speed * speed + 1); // an S-curve: no kink as the fingers speed up
            restX += dx * PixelsPerPad * gain * Speed; restY += dy * PixelsPerPad * gain * Speed;
        }

        static double Alpha(double cutoffHz, double dt) { return dt / (dt + 1 / (2 * Math.PI * cutoffHz)); }

        // Called regularly from a timer: lets go if the touchpad has stopped reporting.
        public void Check(double now)
        {
            lock (gate)
            {
                if (!down) return;
                if (liftedAt > 0 ? now - liftedAt > Grace : now - lastAt > Quiet) Stop(liftedAt == 0);
            }
        }

        public void Release() { lock (gate) Stop(true); }

        // ignoreRest: the rest of this touch does nothing (until every finger has lifted).
        void Stop(bool ignoreRest)
        {
            if (down) { down = false; button(false); }
            watching = false;
            liftedAt = 0;
            spent = ignoreRest;
        }
    }
}
