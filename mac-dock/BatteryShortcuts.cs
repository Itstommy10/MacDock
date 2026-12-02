// Lenovo shortcuts in the menu bar's battery panel: Conservation mode, Rapid Charge and Battery Saver. Shown only when the
// Lenovo power driver answers (see LenovoControl.cs). Setting (dock.txt): bar-lenovo, default on.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MacDock
{
    static partial class Panels
    {
        public static bool LenovoShortcutsOn { get { return SetCfg.GetBool("bar-lenovo", true); } set { SetCfg.SetBool("bar-lenovo", value); } }

        // Last read from the driver; Unknown means no support (or not read yet), and the tiles stay hidden.
        static volatile ChargeMode barCharge = ChargeMode.Unknown;
        static volatile bool barChargeBusy;

        static bool LenovoShortcutsShown { get { return LenovoShortcutsOn && barCharge != ChargeMode.Unknown; } }

        // Firmware calls: off the UI thread only.
        static void ReadBarCharge() { barCharge = Lenovo.IsLenovoPc && Lenovo.Available ? Lenovo.ReadCharge() : ChargeMode.Unknown; }

        static void AddLenovoShortcuts(List<PanelRow> rows)
        {
            rows.Add(PanelRow.MenuLine());
            rows.Add(ChargeTile("Conservation Mode", "leaf", ChargeMode.Conservation));
            rows.Add(ChargeTile("Rapid Charge", "bolt", ChargeMode.Rapid));

            bool saver = BatterySaver.IsOn;
            PanelRow s = PanelRow.Tile("Battery Saver", SaverText(saver), "saver", saver, false, null);
            s.KeepOpen = true;
            s.Menu = true;
            s.Click = () =>
            {
                bool want = !s.Active;
                s.Active = want;
                s.Sub = SaverText(want);
                Task.Run(() => BatterySaver.Set(want));
            };
            rows.Add(s);
        }

        static string SaverText(bool on) { return !on ? "Off" : SystemInfo.OnAc && !BatterySaver.Live ? "Starts when unplugged" : "On"; }

        static PanelRow ChargeTile(string title, string glyph, ChargeMode mine)
        {
            bool on = barCharge == mine;
            PanelRow tile = PanelRow.Tile(title, on ? "On" : "Off", glyph, on, false, null);
            tile.KeepOpen = true;
            tile.Menu = true;
            tile.Click = () =>
            {
                if (barChargeBusy) return;
                ChargeMode want = barCharge == mine ? ChargeMode.Normal : mine;
                barChargeBusy = true;
                barCharge = want; // shown at once; the read after the change corrects it
                tile.Active = want == mine;
                tile.Sub = tile.Active ? "On" : "Off";
                Task.Run(() =>
                {
                    try { if (!Lenovo.SetCharge(want)) Program.Log("Lenovo charge mode not taken: " + want); ReadBarCharge(); }
                    catch (Exception e) { Program.Log(e); }
                    finally { barChargeBusy = false; }
                });
            };
            // The two charge modes exclude each other.
            tile.Sync = () =>
            {
                bool now = barCharge == mine;
                if (now == tile.Active) return false;
                tile.Active = now;
                tile.Sub = now ? "On" : "Off";
                return true;
            };
            return tile;
        }
    }
}
