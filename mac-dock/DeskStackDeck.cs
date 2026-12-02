// The editor's card list on the compositor: each card (picture, label, "−" badge) is uploaded once; scrolling,
// snapping, rubber-banding and the jiggle only move and fade those pictures, so a frame costs next to nothing.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Windows.UI.Composition;

namespace MacDock
{
    sealed partial class DeskStackEdit
    {
        const int Edge = 16; // room round a card's picture for its badge and the jiggle
        FanGpu deck;
        bool deckOn;         // the compositor shows the cards; the window draws only what is round them
        object deckRoot;     // ContainerVisual
        readonly Dictionary<DeskItem, object> nodes = new Dictionary<DeskItem, object>(); // ContainerVisual
        readonly List<object> dotNodes = new List<object>();                             // SpriteVisual
        object white;        // CompositionSurfaceBrush
        readonly Random jiggle = new Random();
        readonly Dictionary<DeskItem, object> rocks = new Dictionary<DeskItem, object>(); // ScalarKeyFrameAnimation
        readonly HashSet<DeskItem> rocking = new HashSet<DeskItem>();

        // The cards are drawn and uploaded before the open motion starts; landing only has to show them.
        void DeckBuild()
        {
            if (deck != null || Motion.Reduced || Cards == null) return;
            try { deck = FanGpu.Take(); if (deck != null) BuildDeck(); }
            catch (Exception e) { FanGpu.Fail(e); DeckStop(); }
        }

        void DeckStart()
        {
            DeckBuild();
            if (deck == null || Cards == null) return;
            try { SyncDeck(); PlaceDeck(); deck.Show(DeckArea); deckOn = true; }
            catch (Exception e) { FanGpu.Fail(e); DeckStop(); }
        }

        void DeckStop()
        {
            deckOn = false; path = null;
            nodes.Clear(); rocks.Clear(); rocking.Clear(); dotNodes.Clear(); deckRoot = null; white = null;
            if (deck == null) return;
            deck.Seen(false); deck.Release(); deck = null;
        }

        Rectangle DeckArea { get { return Rectangle.FromLTRB(Left, Top + (int)(66 * scale), Left + Width, Top + (int)((Panel - 8) * scale)); } }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void BuildDeck()
        {
            Compositor c = deck.Compositor;
            ContainerVisual root = c.CreateContainerVisual();
            Rectangle a = DeckArea;
            root.Size = new Vector2(a.Width, a.Height);
            root.Clip = c.CreateInsetClip();
            deck.Root.Children.InsertAtTop(root);
            deckRoot = root;
            using (var dot = new Bitmap(16, 16, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(dot)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.FillEllipse(Brushes.White, 0, 0, 15.5f, 15.5f); }
                white = deck.Upload(dot);
            }
            SyncDeck();
            PlaceDeck();
        }

        // one picture per card the stack holds now
        [MethodImpl(MethodImplOptions.NoInlining)]
        void SyncDeck()
        {
            var cards = Cards;
            var root = (ContainerVisual)deckRoot;
            if (cards == null || root == null) return;
            foreach (DeskItem gone in nodes.Keys.Where(k => !cards.Contains(k)).ToList()) { root.Children.Remove((ContainerVisual)nodes[gone]); nodes.Remove(gone); rocks.Remove(gone); rocking.Remove(gone); }
            Compositor c = deck.Compositor;
            foreach (DeskItem item in cards.Where(k => !nodes.ContainsKey(k)).ToList())
            {
                Surface face = Face(item);
                int w = face.Width + 2 * Edge, h = face.Height + 2 * Edge + (int)(24 * scale);
                ContainerVisual node = c.CreateContainerVisual();
                node.Size = new Vector2(w, h);
                node.CenterPoint = new Vector3(w / 2f, Edge + face.Height / 2f, 0);
                SpriteVisual picture = c.CreateSpriteVisual(); picture.Size = node.Size;
                using (var b = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    using (Graphics g = Graphics.FromImage(b))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(face.Bitmap, new Rectangle(Edge, Edge, face.Width, face.Height), 0, 0, face.Width, face.Height, GraphicsUnit.Pixel);
                        g.PixelOffsetMode = PixelOffsetMode.Default;
                        float bx = Edge + 4 * scale, by = Edge + 4 * scale, r = 13 * scale;
                        using (var ink = new SolidBrush(Color.FromArgb(235, 120, 120, 128))) g.FillEllipse(ink, bx - r, by - r, 2 * r, 2 * r);
                        using (var p = new Pen(Color.White, 2.6f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(p, bx - 6 * scale, by, bx + 6 * scale, by);
                        g.ScaleTransform(scale, scale);
                        WxArt.Text(g, Name(item.Type), 12.5f, false, Color.FromArgb(220, 255, 255, 255), 0, (Edge + face.Height) / scale + 4, w / scale, 18, StringAlignment.Center);
                    }
                    picture.Brush = deck.Upload(b);
                }
                node.Children.InsertAtTop(picture);
                // the jiggle: about a degree to each side, every card on its own beat
                var rock = c.CreateScalarKeyFrameAnimation();
                var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0), new Vector2(0.55f, 1));
                float angle = (1.0f + (float)jiggle.NextDouble() * 0.3f) * (jiggle.Next(2) == 0 ? 1 : -1);
                rock.InsertKeyFrame(0, 0); rock.InsertKeyFrame(0.25f, angle, ease); rock.InsertKeyFrame(0.75f, -angle, ease); rock.InsertKeyFrame(1, 0, ease);
                rock.Duration = TimeSpan.FromMilliseconds(250 + jiggle.Next(70));
                rock.DelayTime = TimeSpan.FromMilliseconds(jiggle.Next(140));
                rock.IterationBehavior = AnimationIterationBehavior.Forever;
                rocks[item] = rock;
                root.Children.InsertAtTop(node);
                nodes[item] = node;
            }
            foreach (object d in dotNodes) root.Children.Remove((SpriteVisual)d);
            dotNodes.Clear();
            for (int i = 0; i < cards.Count; i++)
            {
                SpriteVisual d = c.CreateSpriteVisual(); d.Brush = (CompositionBrush)white;
                root.Children.InsertAtTop(d); dotNodes.Add(d);
            }
        }

        // how a card at "d" places from the middle looks
        void Look(DeskItem card, ContainerVisual node, double d, out Vector3 at, out float k, out float alpha)
        {
            float near = (float)Math.Min(1, Math.Abs(d)), cy = Middle + (float)d * Step();
            k = 1 - 0.12f * near; alpha = 1 - 0.45f * near;
            if (card == held) { cy = heldY; k = 1.05f; alpha = 1; }
            if (card == fresh) { float u = (float)Math.Max(0, grow.Value); k *= 0.4f + 0.6f * u; alpha *= Math.Min(1, u); }
            at = new Vector3(Width / 2f - node.Size.X / 2, (cy - 10 - 66) * scale - node.CenterPoint.Y, 0);
        }

        float DotOn(int i, double p) { return (float)Math.Max(0, 1 - Math.Abs(i - p)); }

        // where every card and dot is now
        [MethodImpl(MethodImplOptions.NoInlining)]
        void PlaceDeck()
        {
            var cards = Cards;
            var root = (ContainerVisual)deckRoot;
            if (cards == null || root == null) return;
            float away = (float)Math.Max(0, Math.Min(1, page.Value)), top = 66;
            root.Opacity = 1 - away;
            root.Offset = new Vector3(-away * Width, 0, 0);
            for (int i = 0; i < cards.Count; i++)
            {
                object o;
                if (!nodes.TryGetValue(cards[i], out o)) continue;
                var node = (ContainerVisual)o;
                double d = i - pos.Value;
                Vector3 at; float k, alpha;
                Look(cards[i], node, d, out at, out k, out alpha);
                node.IsVisible = Math.Abs(d) <= 1.6 || cards[i] == held;
                node.Scale = new Vector3(k, k, 1);
                // whole pixels, so the card at rest is shown dot for dot
                node.Offset = new Vector3((float)Math.Round(at.X), (float)Math.Round(at.Y), 0);
                // the card in the middle stands still and sharp; the others jiggle
                bool still = cards[i] == held || (Math.Abs(d) < 0.5);
                if (still && rocking.Remove(cards[i])) { node.StopAnimation("RotationAngleInDegrees"); node.RotationAngleInDegrees = 0; }
                else if (!still && rocking.Add(cards[i])) node.StartAnimation("RotationAngleInDegrees", (ScalarKeyFrameAnimation)rocks[cards[i]]);
                node.Opacity = alpha;
            }
            for (int i = 0; i < dotNodes.Count; i++)
            {
                var dot = (SpriteVisual)dotNodes[i];
                float on = DotOn(i, pos.Value), size = (6 + on) * scale;
                dot.Size = new Vector2(size, size);
                dot.Offset = new Vector3((W - 18) * scale, (Middle - (cards.Count - 1) * 6 + i * 12 - top) * scale, 0);
                dot.Opacity = 0.35f + 0.6f * on;
            }
        }

        // ---------- the snap: worked out once, then run by Windows at the screen's refresh rate ----------

        const double FlightSeconds = 0.5;
        const int FlightSamples = 90;
        double[] path;
        double flightTo;
        readonly System.Diagnostics.Stopwatch flight = new System.Diagnostics.Stopwatch();
        bool Flying { get { return path != null; } }

        double PathNow()
        {
            double u = Math.Max(0, Math.Min(1, flight.Elapsed.TotalSeconds / FlightSeconds)) * FlightSamples;
            int n = Math.Min(FlightSamples - 1, (int)u);
            return path[n] + (path[n + 1] - path[n]) * (u - n);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Fly(double to)
        {
            var cards = Cards;
            if (cards == null || deckRoot == null) return;
            var s = pos;
            if (Flying) { double now = PathNow(); s = new Spring(now); s.Velocity = (path[Math.Min(FlightSamples, (int)(flight.Elapsed.TotalSeconds / FlightSeconds * FlightSamples) + 1)] - now) * FlightSamples / FlightSeconds; }
            path = new double[FlightSamples + 1];
            path[0] = s.Value;
            for (int n = 1; n <= FlightSamples; n++) { s.Step(to, IslandTheme.PageSpring, 0.86, FlightSeconds / FlightSamples); path[n] = s.Value; }
            path[FlightSamples] = to; flightTo = to;
            Compositor c = deck.Compositor;
            var linear = c.CreateLinearEasingFunction();
            TimeSpan span = TimeSpan.FromSeconds(FlightSeconds);
            for (int i = 0; i < cards.Count; i++)
            {
                object o;
                if (!nodes.TryGetValue(cards[i], out o)) continue;
                var node = (ContainerVisual)o;
                var move = c.CreateVector3KeyFrameAnimation();
                var grown = c.CreateVector3KeyFrameAnimation();
                var seen = c.CreateScalarKeyFrameAnimation();
                bool shows = false;
                for (int n = 0; n <= FlightSamples; n++)
                {
                    float t = n / (float)FlightSamples, k, alpha; Vector3 at;
                    double d = i - path[n];
                    shows |= Math.Abs(d) <= 1.6;
                    Look(cards[i], node, d, out at, out k, out alpha);
                    if (n == FlightSamples) at = new Vector3((float)Math.Round(at.X), (float)Math.Round(at.Y), 0);
                    move.InsertKeyFrame(t, at, linear); grown.InsertKeyFrame(t, new Vector3(k, k, 1), linear); seen.InsertKeyFrame(t, alpha, linear);
                }
                node.IsVisible = shows;
                if (!shows) continue;
                move.Duration = grown.Duration = seen.Duration = span;
                node.StartAnimation("Offset", move); node.StartAnimation("Scale", grown); node.StartAnimation("Opacity", seen);
            }
            for (int i = 0; i < dotNodes.Count; i++)
            {
                var dot = (SpriteVisual)dotNodes[i];
                var wide = c.CreateVector2KeyFrameAnimation();
                var seen = c.CreateScalarKeyFrameAnimation();
                for (int n = 0; n <= FlightSamples; n++)
                {
                    float t = n / (float)FlightSamples, on = DotOn(i, path[n]), size = (6 + on) * scale;
                    wide.InsertKeyFrame(t, new Vector2(size, size), linear); seen.InsertKeyFrame(t, 0.35f + 0.6f * on, linear);
                }
                wide.Duration = seen.Duration = span;
                dot.StartAnimation("Size", wide); dot.StartAnimation("Opacity", seen);
            }
            flight.Restart();
        }

        // Ends a flight where it is now (or where it was going, once it is over).
        void Halt()
        {
            if (!Flying) return;
            double here = flight.Elapsed.TotalSeconds >= FlightSeconds ? flightTo : PathNow();
            path = null;
            foreach (object o in nodes.Values) { var n = (ContainerVisual)o; n.StopAnimation("Offset"); n.StopAnimation("Scale"); n.StopAnimation("Opacity"); }
            foreach (object o in dotNodes) { var d = (SpriteVisual)o; d.StopAnimation("Size"); d.StopAnimation("Opacity"); }
            pos = new Spring(here);
            PlaceDeck();
        }
    }
}
