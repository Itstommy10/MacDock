// Settings page "Phone notifications".

using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;

namespace MacDock
{
    sealed partial class SettingsForm
    {
        bool phoneWatching;

        void PhoneRebuild() { OnUi(() => { if (current == "phone") BuildPage(current); }); }

        void PhonePage()
        {
            if (!phoneWatching)
            {
                phoneWatching = true;
                PhoneLink.Changed += PhoneRebuild;
                Disposed += (s, e) => PhoneLink.Changed -= PhoneRebuild;
            }
            bool on = PhoneLink.On;
            SetCard c = NewCard();
            Toggle(c, "Show phone notifications", on, v => { SetCfg.SetBool("phone-notifs", v); PhoneLink.Apply(); BeginInvoke((Action)(() => BuildPage(current))); });
            Note("Shown in the Dynamic Island. Stays on Wi-Fi or Bluetooth.");
            if (!on) return;

            Head("Android");
            c = NewCard();
            Link(c, "Paired Android phone", PhoneLinkBt.DeviceName ?? "Choose...", ChooseAndroid);
            if (PhoneLinkBt.Address != null)
            {
                bool link = SetCfg.GetBool("phone-notifs-android", false);
                Info(c, "Status", PhoneLinkBt.Status);
                Link(c, link ? "Disconnect" : "Connect", null, () => { SetCfg.SetBool("phone-notifs-android", !link); PhoneLink.Apply(); BeginInvoke((Action)(() => BuildPage(current))); });
            }
            Link(c, "Pair in Windows", null, PairInWindows);
            if (PhoneLinkBt.Address != null) Link(c, "Refresh", null, () => { PhoneLinkBt.Stop(); PhoneLink.Apply(); });
            Note("Install MacDockCompanion.apk on the phone and choose this PC.");

            Head("iPhone");
            c = NewCard();
            Link(c, "Paired iPhone", PhoneLinkAncs.DeviceName ?? "Choose...", ChooseIPhone);
            if (PhoneLinkAncs.DeviceId != null)
            {
                bool connect = SetCfg.GetBool("phone-notifs-ios", false);
                Info(c, "Status", PhoneLinkAncs.Status);
                Link(c, connect ? "Disconnect" : "Connect", null, () => { SetCfg.SetBool("phone-notifs-ios", !connect); PhoneLink.Apply(); BeginInvoke((Action)(() => BuildPage(current))); });
            }
            Link(c, "Pair in Windows", null, PairInWindows);
            if (PhoneLinkAncs.DeviceId != null) Link(c, "Refresh", null, () => { PhoneLinkAncs.Stop(); PhoneLink.Apply(); });
            Note("iPhone: Bluetooth > (i) by this PC > Share System Notifications.");
        }

        void PairInWindows()
        {
            try { System.Diagnostics.Process.Start("ms-settings:bluetooth"); } catch (Exception ex) { Program.Log(ex); }
        }

        void ChooseAndroid()
        {
            var at = Cursor.Position;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<BtDevice> found = BtClassic.Paired();
                OnUi(() =>
                {
                    var menu = new ContextMenuStrip();
                    if (found.Count == 0) menu.Items.Add("No paired phone found: use Pair in Windows").Enabled = false;
                    foreach (BtDevice d in found)
                    {
                        BtDevice pick = d;
                        menu.Items.Add(pick.Name, null, (s, e) =>
                        {
                            PhoneLinkBt.Stop();
                            SetCfg.Set("phone-notifs-android-addr", pick.Address.ToString("X12"), false);
                            SetCfg.Set("phone-notifs-android-name", pick.Name, false);
                            SetCfg.SetBool("phone-notifs-android", true);
                            PhoneLink.Apply();
                            BeginInvoke((Action)(() => BuildPage(current)));
                        });
                    }
                    menu.Show(at);
                });
            });
        }

        void ChooseIPhone()
        {
            var at = Cursor.Position;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<KeyValuePair<string, string>> found;
                try { found = PhoneLinkAncs.Paired(); }
                catch (Exception ex) { Program.Log(ex); found = new List<KeyValuePair<string, string>>(); }
                OnUi(() =>
                {
                    var menu = new ContextMenuStrip();
                    if (found.Count == 0) menu.Items.Add("No paired iPhone found: use Pair in Windows").Enabled = false;
                    foreach (var d in found)
                    {
                        var pick = d;
                        menu.Items.Add(pick.Value, null, (s, e) =>
                        {
                            PhoneLinkAncs.Stop();
                            SetCfg.Set("phone-notifs-ios-id", pick.Key, false);
                            SetCfg.Set("phone-notifs-ios-name", pick.Value, false);
                            PhoneLink.Apply();
                            BeginInvoke((Action)(() => BuildPage(current)));
                        });
                    }
                    menu.Show(at);
                });
            });
        }
    }
}
