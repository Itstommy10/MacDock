// Siri's listening wave and thinking dots: a CPU port of the two shaders in Siri27SiriAnimation
// (https://github.com/WillSuo-Github/Siri27SiriAnimation), changed to settle without overshoot.
//
// MIT License
// Copyright (c) 2026 Will Suo
// Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
// documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
// rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
// persons to whom the Software is furnished to do so, subject to the following conditions:
// The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
// WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
// COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading.Tasks;

namespace MacDock
{
    static class SiriLight
    {
        static Bitmap wave, dots; // reused every frame (UI thread only)
        static int[] wavePixels, dotPixels;

        // "area" in drawing units; "level" 0..1 is how loud the voice is.
        public static void Wave(Graphics g, RectangleF area, double time, float level, float alpha)
        {
            if (alpha <= 0.01f || area.Width < 4 || area.Height < 4) return;
            Rectangle r = Device(g, area);
            int w = r.Width, h = r.Height;
            Ensure(ref wave, ref wavePixels, w, h);
            int[] px = wavePixels;
            float t = (float)time;
            float low = Clamp(0.45f + 0.45f * Sin(t * 0.8f) * Sin(t * 0.37f + 1));
            float mid = Clamp(0.40f + 0.40f * Sin(t * 1.7f + 2) * Sin(t * 0.53f));
            float high = Clamp(0.30f + 0.30f * Sin(t * 2.9f + 4) * Sin(t * 0.71f + 2));
            float drift = (float)(time % (20 * Math.PI)) * 2.4f, voice = 0.7f + 0.6f * level;
            float a1 = (0.32f + 0.06f * low) * voice, a2 = a1 + (0.05f * mid + 0.06f * high) * voice;
            float ab = 2.6f + 0.8f * mid + 0.5f * high, inten = 0.01f * (2 + 1.5f * low), soft = 0.01f * (2.5f + 0.4f * mid);
            float wide = Math.Max(w / (float)h / 0.6f, 1), aspect = w / (float)h;
            float fill = 3 * inten; // the glow filling the space between the white line and each colour

            // everything that depends on the column only: 4 colour lines, the white one, the side falloff
            var col = new float[w * 6];
            for (int x = 0; x < w; x++)
            {
                float sx = ((x + 0.5f) * 2 / w - 1) * aspect, ux = sx / 0.6f, xn = ux / wide;
                float env = Cos(1.5707963f * Math.Min(Math.Abs(0.9f * xn), 1)); env *= env;
                for (int s = 0; s < 4; s++) col[x * 6 + s] = a2 * env * Sin(ux + drift - ab + 2 * ab * s / 3f);
                col[x * 6 + 4] = a1 * env * Sin(ux * 1.1f + drift);
                col[x * 6 + 5] = (float)Math.Exp(-(xn * 1.7f) * (xn * 1.7f));
            }
            float gain = alpha * 255;
            Parallel.For(0, h, y =>
            {
                float screen = 1 - (y + 0.5f) * 2 / h, py = screen / 0.6f;
                float e = Clamp((Math.Abs(screen) - 1) / -0.4f), edge = e * e * (3 - 2 * e);
                for (int x = 0; x < w; x++)
                {
                    int c = x * 6;
                    float main = col[c + 4], red = 0, green = 0, blue = 0;
                    for (int s = 0; s < 4; s++) // red, yellow, cyan, blue
                    {
                        float yl = col[c + s], d = py - yl;
                        float gap = Math.Max(0, Math.Max(py - Math.Max(main, yl), Math.Min(main, yl) - py));
                        float v = inten / ((float)Math.Sqrt(d * d + soft * soft) + 0.03f) + fill / (gap + 0.08f);
                        if (s < 2) red += v;
                        if (s == 1 || s == 2) green += v;
                        if (s >= 2) blue += v;
                    }
                    float dm = py - main, white = 0.5f * inten / ((float)Math.Sqrt(dm * dm + soft * soft) + 0.03f), k = edge * col[c + 5];
                    px[y * w + x] = Light(Boost(red * 0.5f + white) * k, Boost(green * 0.5f + white) * k, Boost(blue * 0.5f + white) * k, gain);
                }
            });
            Show(g, wave, px, r);
        }

        // Six drops of light that circle, pass through each other, gather and burst. "radius" is the ring's, in drawing units.
        public static void Dots(Graphics g, float cx, float cy, float radius, double time, float alpha)
        {
            if (alpha <= 0.01f || radius < 2) return;
            float half = radius / 0.17f * 0.5f; // the shader's unit square, cut to where there is light
            Rectangle r = Device(g, new RectangleF(cx - half, cy - half, half * 2, half * 2));
            int w = r.Width, h = r.Height;
            Ensure(ref dots, ref dotPixels, w, h);
            int[] px = dotPixels;
            const float Tau = 6.2831853f;
            float t = (float)time;
            float te = t % 6, k = (float)Math.Floor(t / 6) % 2, tg = t % 12;
            float gather = Settle((tg - 9.2f) * 1.8f, 7.5f) - Settle(tg - 10, 4);
            float gc = Clamp(gather), tb = tg - 10;
            float c01 = Clamp((Math.Min(tb, 0) + 0.3f) / 0.3f), charge = c01 * c01 * (3 - 2 * c01) * gc;
            float flash = tb > 0 ? (float)Math.Exp(-tb * 7) : 0;
            float bright = (1 - 0.15f * gc) * (1 + 0.35f * charge + 1.2f * flash);

            var dot = new float[6 * 7]; // direction, distance out, radius, squash, turn
            for (int i = 0; i < 6; i++)
            {
                float seed = Hash(i), ang = i / 6f * Tau + t * 0.35f;
                int pair = i % 3;
                float ring = 0.17f + 0.010f * Sin(t) + 0.007f * Sin(t * 1.3f + seed * Tau);
                bool mover = i < 3 ? (k + pair) % 2 <= 0.5f : (k + pair) % 2 >= 0.5f;
                float go = pair * 0.33f, back = 0.99f + pair * 0.33f;
                float m = mover ? Settle(te - go, 4) - Settle(te - back, 4) : 0;
                float recoil = mover ? 0 : Settle(te - go - 0.11f, 4) - Settle(te - back - 0.11f, 4);
                float size = Radius(i, seed, t);
                size = (size + (0.036f - size) * gc) * (1 - 0.18f * charge);
                int j = (i + 3) % 6;
                float deep = -(ring + 0.035f) - 0.12f * Radius(j, Hash(j), t);
                float radial = ring + (deep - ring) * m + 0.035f * recoil;
                radial += (0.008f - radial) * gather;
                float turn = t * 0.35f + i;
                int o = i * 7;
                dot[o] = Cos(ang); dot[o + 1] = Sin(ang); dot[o + 2] = radial; dot[o + 3] = size;
                dot[o + 4] = 0.075f * (0.5f + 0.5f * Sin(t * 0.9f + i * 2)) * (1 - gc); dot[o + 5] = Cos(turn); dot[o + 6] = Sin(turn);
            }
            float gain = alpha * 255;
            Parallel.For(0, h, y =>
            {
                float py = 0.5f - (y + 0.5f) / h;
                for (int x = 0; x < w; x++)
                {
                    float ux = (x + 0.5f) / w - 0.5f;
                    if (ux * ux + py * py > 0.25f) { px[y * w + x] = 0; continue; }
                    float tr = 1e5f, tgr = 1e5f, tbl = 1e5f;
                    for (int i = 0; i < 6; i++)
                    {
                        int o = i * 7;
                        float dx = dot[o], dy = dot[o + 1];
                        for (int c = 0; c < 3; c++) // a slight colour split along each dot's direction
                        {
                            float at = dot[o + 2] + c * 0.0025f;
                            float ax = ux - at * dx, ay = py - at * dy;
                            float rx = (dot[o + 5] * ax + dot[o + 6] * ay) * (1 + dot[o + 4]), ry = (-dot[o + 6] * ax + dot[o + 5] * ay) * (1 - dot[o + 4]);
                            float sd = (float)Math.Sqrt(rx * rx + ry * ry) - dot[o + 3];
                            if (c == 0) tr = Merge(tr, sd); else if (c == 1) tgr = Merge(tgr, sd); else tbl = Merge(tbl, sd);
                        }
                    }
                    px[y * w + x] = Light(Core(tr) * bright, Core(tgr) * bright, Core(tbl) * bright, gain);
                }
            });
            Show(g, dots, px, r);
        }

        static float Sin(float v) { return (float)Math.Sin(v); }
        static float Cos(float v) { return (float)Math.Cos(v); }
        static float Clamp(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
        static float Hash(int n) { double v = Math.Sin(n * 127.1 + 311.7) * 43758.5453; return (float)(v - Math.Floor(v)); }
        static float Settle(float tau, float l) { return tau <= 0 ? 0 : 1 - (float)Math.Exp(-l * tau) * (1 + l * tau); } // critically damped
        static float Radius(int i, float seed, float t) { return 0.036f + 0.010f * Sin(t * 1.3f + seed * 6.2831853f) + 0.005f * Sin(t * 2.4f + i * 1.3f); }
        static float Merge(float a, float b) { float v = Math.Max(0.08f - Math.Abs(a - b), 0) / 0.08f; return Math.Min(a, b) - v * v * 0.02f; }
        static float Boost(float v) { return v <= 0 ? 0 : v * (float)Math.Sqrt(v); } // power 1.5

        static float Core(float sd)
        {
            sd = Math.Max(sd, 0) + 1e-4f;
            if (sd >= 0.56f) return 0;
            float core = Math.Min(1, 0.0025f / (float)Math.Pow(sd, 1.35)), e = Clamp((sd - 0.02f) / 0.54f);
            return (float)Math.Pow(core * (1 - e * e * (3 - 2 * e)), 1 / 1.2);
        }

        // Light on a dark ground, premultiplied: as opaque as it is bright.
        static int Light(float r, float g, float b, float gain)
        {
            int ir = (int)(Math.Min(1, r) * gain), ig = (int)(Math.Min(1, g) * gain), ib = (int)(Math.Min(1, b) * gain);
            int a = Math.Max(ir, Math.Max(ig, ib));
            return a << 24 | ir << 16 | ig << 8 | ib;
        }

        // Whole screen pixels, so the light is drawn 1:1.
        static Rectangle Device(Graphics g, RectangleF area)
        {
            var p = new[] { area.Location, new PointF(area.Right, area.Bottom) };
            g.TransformPoints(CoordinateSpace.Device, CoordinateSpace.World, p);
            return new Rectangle((int)Math.Round(p[0].X), (int)Math.Round(p[0].Y), Math.Max(1, (int)Math.Round(p[1].X - p[0].X)), Math.Max(1, (int)Math.Round(p[1].Y - p[0].Y)));
        }

        static void Ensure(ref Bitmap b, ref int[] pixels, int w, int h)
        {
            if (b == null || b.Width < w || b.Height < h)
            {
                int bw = Math.Max(w, b == null ? 0 : b.Width), bh = Math.Max(h, b == null ? 0 : b.Height);
                if (b != null) b.Dispose();
                b = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
            }
            if (pixels == null || pixels.Length < w * h) pixels = new int[w * h];
        }

        static void Show(Graphics g, Bitmap b, int[] pixels, Rectangle r)
        {
            BitmapData data = b.LockBits(new Rectangle(0, 0, r.Width, r.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try { for (int y = 0; y < r.Height; y++) System.Runtime.InteropServices.Marshal.Copy(pixels, y * r.Width, new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), r.Width); }
            finally { b.UnlockBits(data); }
            var state = g.Save();
            g.ResetTransform();
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(b, r, new Rectangle(0, 0, r.Width, r.Height), GraphicsUnit.Pixel);
            g.Restore(state);
        }
    }
}
