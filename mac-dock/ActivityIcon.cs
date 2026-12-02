// The Activity Monitor window icon, drawn in code in the macOS style (dark rounded square, green and white activity graph).
// Built once as a multi-size icon (16 to 256 px, PNG entries) for the title bar, taskbar and Alt+Tab.
// C# 5 only.

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace MacDock
{
    static class ActivityIcon
    {
        static Icon cached;

        public static Icon Get()
        {
            if (cached != null) return cached;
            try
            {
                int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
                var pngs = new byte[sizes.Length][];
                for (int i = 0; i < sizes.Length; i++)
                    using (Bitmap b = Render(sizes[i]))
                    using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); pngs[i] = ms.ToArray(); }
                using (var ico = new MemoryStream())
                using (var w = new BinaryWriter(ico))
                {
                    w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                    int offset = 6 + 16 * sizes.Length;
                    for (int i = 0; i < sizes.Length; i++)
                    {
                        w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                        w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                        w.Write(pngs[i].Length); w.Write(offset);
                        offset += pngs[i].Length;
                    }
                    for (int i = 0; i < sizes.Length; i++) w.Write(pngs[i]);
                    w.Flush(); ico.Position = 0;
                    cached = new Icon(ico);
                }
            }
            catch (Exception ex) { Program.Log("Activity Monitor icon failed: " + ex.Message); }
            return cached;
        }

        internal static Bitmap Render(int s)
        {
            var bmp = new Bitmap(s, s, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float pad = s * 0.055f, size = s - 2 * pad, rad = size * 0.225f;
                var box = new RectangleF(pad, pad, size, size);
                using (GraphicsPath tile = Round(box, rad))
                {
                    using (var b = new LinearGradientBrush(box, Color.FromArgb(255, 70, 70, 74), Color.FromArgb(255, 18, 18, 20), 90f)) g.FillPath(b, tile);
                    GraphicsState st = g.Save(); g.SetClip(tile);
                    // faint grid, like the real icon's graph paper
                    using (var pen = new Pen(Color.FromArgb(34, 255, 255, 255), Math.Max(1f, s / 128f)))
                        for (int i = 1; i < 4; i++) g.DrawLine(pen, box.X, box.Y + size * i / 4f, box.Right, box.Y + size * i / 4f);
                    // activity curve: filled green below, white line on top
                    float[] ys = { 0.62f, 0.55f, 0.66f, 0.40f, 0.72f, 0.34f, 0.58f, 0.48f, 0.60f };
                    var pts = new PointF[ys.Length];
                    for (int i = 0; i < ys.Length; i++) pts[i] = new PointF(box.X + size * i / (ys.Length - 1f), box.Y + size * (0.15f + ys[i] * 0.7f));
                    var fill = new PointF[pts.Length + 2];
                    Array.Copy(pts, fill, pts.Length); fill[pts.Length] = new PointF(box.Right, box.Bottom); fill[pts.Length + 1] = new PointF(box.X, box.Bottom);
                    using (var path = new GraphicsPath())
                    {
                        path.AddCurve(pts, 0.35f);
                        using (var gp = new GraphicsPath())
                        {
                            gp.AddCurve(pts, 0.35f);
                            gp.AddLine(box.Right, pts[pts.Length - 1].Y, box.Right, box.Bottom);
                            gp.AddLine(box.Right, box.Bottom, box.X, box.Bottom);
                            gp.CloseFigure();
                            using (var b = new LinearGradientBrush(box, Color.FromArgb(200, 48, 209, 88), Color.FromArgb(20, 48, 209, 88), 90f)) g.FillPath(b, gp);
                        }
                        using (var glow = new Pen(Color.FromArgb(90, 48, 209, 88), size * 0.07f) { LineJoin = LineJoin.Round }) g.DrawPath(glow, path);
                        using (var line = new Pen(Color.FromArgb(255, 255, 255, 255), Math.Max(1.2f, size * 0.035f)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawPath(line, path);
                    }
                    g.Restore(st);
                    // soft rim
                    using (var rim = new Pen(Color.FromArgb(60, 255, 255, 255), Math.Max(1f, s / 128f))) g.DrawPath(rim, tile);
                }
            }
            return bmp;
        }

        static GraphicsPath Round(RectangleF r, float rad)
        {
            var gp = new GraphicsPath(); float d = rad * 2;
            gp.AddArc(r.X, r.Y, d, d, 180, 90); gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90); gp.CloseFigure();
            return gp;
        }
    }
}
