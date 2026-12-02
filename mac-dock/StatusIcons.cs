// Hiding menu bar status icons: "@bar-hidden id,id" in dock.txt. Right-click an icon to remove it; restore from
// Settings > Menu bar & island > Icons, a right-click on empty bar space, or the logo menu.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MacDock
{
    static partial class BarLayout
    {
        internal static readonly Dictionary<string, string> Names = new Dictionary<string, string> { { "clock", "Date & time" }, { "profile", "Account picture" }, { "bell", "Notifications" }, { "screenshot", "Screenshot button" }, { "record", "Screen record button" },
            { "control", "Control Center" }, { "ccbar", "Controls added from Edit Controls" }, { "privacy", "Microphone and camera indicator" },{ "search", "Search" }, { "siri", "Siri" }, { "battery", "Battery" }, { "wifi", "Network" }, { "sound", "Volume" }, { "bluetooth", "Bluetooth" }, { "weather", "Weather" }, { "netspeed", "Network speed" }, { "stats", "Status readouts (CPU, memory...)" }, { "tray", "Windows tray icons" } };

        internal static HashSet<string> Hidden()
        {
            return new HashSet<string>((SetCfg.Get("bar-hidden") ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(id => Array.IndexOf(BarDefaultOrder, id) >= 0));
        }

        internal static void SetHidden(string id, bool hide)
        {
            HashSet<string> h = Hidden();
            if (hide ? !h.Add(id) : !h.Remove(id)) return;
            SetCfg.Set("bar-hidden", h.Count == 0 ? null : string.Join(",", BarDefaultOrder.Where(h.Contains).ToArray()), false);
        }

        internal static void RestoreAll() { SetCfg.Set("bar-hidden", null, false); }
    }

    sealed partial class TopBar
    {
        // How much of each item is showing (0 = removed, 1 = fully shown); slides between the two.
        readonly Dictionary<string, float> itemShown = new Dictionary<string, float>();
        readonly Stopwatch itemWatch = new Stopwatch();
        HashSet<string> hiddenItems = new HashSet<string>();
        VsyncDriver itemVsync;
        bool itemsMoving;

        void DrawBlock(Graphics g, string id, Action draw, Func<float> edge, Action<float> setEdge, int gap)
        {
            float target = hiddenItems.Contains(id) ? 0f : 1f, t;
            if (!itemShown.TryGetValue(id, out t)) itemShown[id] = t = target;
            if (t != target && !itemsMoving)
            {
                itemsMoving = true;
                itemWatch.Restart();
                if (itemVsync == null) itemVsync = new VsyncDriver(this, ItemStep);
                itemVsync.Wake();
            }
            if (t <= 0f) return;

            float before = edge();
            int firstHit = hits.Count;
            if (t >= 1f)
            {
                draw();
                if (edge() < before) setEdge(edge() - gap);
            }
            else
            {
                // Measure invisibly, then draw it sliding out from behind its right-hand neighbour.
                GraphicsState s = g.Save();
                g.SetClip(RectangleF.Empty);
                draw();
                float w = before - edge();
                if (w > 0) w += gap;
                g.Restore(s);
                setEdge(before);
                float eased = t * t * (3 - 2 * t), part = w * eased;
                s = g.Save();
                g.SetClip(new RectangleF(before - part, 0, part, BarHeight));
                g.TranslateTransform(w - part, 0);
                draw();
                g.Restore(s);
                setEdge(before - part);
                hits.RemoveRange(firstHit, hits.Count - firstHit); // not clickable while moving
            }
            for (int i = firstHit; i < hits.Count; i++) hits[i].Block = id;
        }

        void ItemStep()
        {
            float step = (float)(itemWatch.Elapsed.TotalMilliseconds / 220.0);
            itemWatch.Restart();
            bool more = false;
            foreach (string id in itemShown.Keys.ToList())
            {
                float target = hiddenItems.Contains(id) ? 0f : 1f, t = itemShown[id];
                t = target > t ? Math.Min(target, t + step) : Math.Max(target, t - step);
                itemShown[id] = t;
                if (t != target) more = true;
            }
            if (!more) { itemsMoving = false; itemVsync.Sleep(); }
            Redraw();
        }

        // Right-click on a status icon, or on empty bar space (the way back when icons were removed).
        void OpenIconMenu(string id, int x)
        {
            CloseMenu();
            ClosePanel();
            if (PopupOpening != null) PopupOpening();
            var m = new List<MenuEntry>();
            if (id != null)
            {
                m.Add(MenuEntry.Item("Remove from Menu Bar", null, () => { BarLayout.SetHidden(id, true); Redraw(); }));
                m.Add(MenuEntry.Sep());
            }
            m.Add(MenuEntry.Item("Restore All Status Bar Icons", null, BarLayout.Hidden().Count == 0 ? null : (Action)(() => { BarLayout.RestoreAll(); Redraw(); })));
            m.Add(MenuEntry.Item("Menu Bar Settings...", null, () => SettingsForm.ShowSettings("menubar")));
            popup = new MenuPopup(m, new Point(Left + Math.Min(x, Width - 260), Top + BarHeight + 2), BarHeight, () => { popup = null; lastKey = null; });
            popup.Show();
        }
    }

    sealed partial class SettingsForm
    {
        void StatusIconsCard()
        {
            Head("Icons");
            SetCard c = NewCard();
            HashSet<string> hidden = BarLayout.Hidden();
            foreach (string each in BarLayout.BarDefaultOrder)
            {
                string id = each;
                bool on = !hidden.Contains(id) && (id != "screenshot" || ScreenCapture.BarShot) && (id != "record" || ScreenCapture.BarRec);
                Toggle(c, BarLayout.Names[id], on, v =>
                {
                    if (v && id == "screenshot") ScreenCapture.BarShot = true;
                    if (v && id == "record") ScreenCapture.BarRec = true;
                    BarLayout.SetHidden(id, !v);
                });
            }
            Toggle(c, "Show battery percentage", TopBar.BatteryPercentShown, v => TopBar.BatteryPercentShown = v);
            if (Lenovo.IsLenovoPc) Toggle(c, "Lenovo shortcuts in the battery menu", Panels.LenovoShortcutsOn, v => Panels.LenovoShortcutsOn = v);
            Link(c, "Restore all", null, () => { BarLayout.RestoreAll(); BeginInvoke((Action)(() => BuildPage("menubar"))); });
            Note("Switch an item off to remove it from the menu bar.");
        }
    }
}
