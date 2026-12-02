// Phone notifications: the shared part. Android comes in from the companion app over Bluetooth
// (PhoneLinkBt.cs), iPhone over Bluetooth ANCS (PhoneLinkAncs.cs). Both end up in the Island's normal notification list (Feed). Nothing runs
// unless Settings > Phone notifications is switched on.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace MacDock
{
    static class PhoneLink
    {
        public static event Action Changed; // status text, pairing state (any thread)

        static readonly object gate = new object();
        static long nextId = -DateTime.UtcNow.Ticks;
        // Newest first; ids are negative so they never collide with Windows' own. Kept in memory only.
        static readonly List<NotificationInfo> items = new List<NotificationInfo>();
        static readonly Dictionary<string, long> keys = new Dictionary<string, long>();

        public static bool On { get { return SetCfg.GetBool("phone-notifs", false); } }

        public static void RaiseChanged() { var c = Changed; if (c != null) c(); }

        // Starts or stops both links to match the settings.
        public static void Apply()
        {
            bool on = On;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    lock (gate)
                    {
                        if (on && SetCfg.GetBool("phone-notifs-android", false)) PhoneLinkBt.Start();
                        else PhoneLinkBt.Stop();
                        if (on && SetCfg.GetBool("phone-notifs-ios", false)) PhoneLinkAncs.Start();
                        else PhoneLinkAncs.Stop();
                    }
                    if (!on) Feed.PhoneClear();
                    RaiseChanged();
                }
                catch (Exception ex) { Program.Log(ex); }
            });
        }

        // key identifies the notification on the phone, so an update replaces it and a removal finds it.
        public static void Post(string key, string app, string device, string title, string body, DateTime time, bool popup)
        {
            NotificationInfo n;
            bool changedText = true;
            lock (items)
            {
                long id;
                NotificationInfo old = keys.TryGetValue(key, out id) ? items.FirstOrDefault(x => x.Id == id) : null;
                if (old != null) { changedText = old.Title != title || old.Body != body; items.Remove(old); }
                else id = Interlocked.Decrement(ref nextId);
                if (old != null && !changedText) time = old.Time;
                keys[key] = id;
                n = new NotificationInfo { Id = id, App = app, PhoneName = string.IsNullOrEmpty(device) || app == device ? null : device, Title = title, Body = body, Time = time > DateTime.Now ? DateTime.Now : time, Attribution = "Phone" };
                items.Add(n);
                items.Sort((a, b) => b.Time.CompareTo(a.Time));
                if (items.Count > 20) items.RemoveRange(20, items.Count - 20);
            }
            Feed.PhoneChanged(popup && changedText ? n : null);
        }

        // Removed on the phone.
        public static void Gone(string key)
        {
            long id;
            lock (items)
            {
                if (!keys.TryGetValue(key, out id)) return;
                keys.Remove(key);
                if (items.RemoveAll(x => x.Id == id) == 0) return;
            }
            Feed.PhoneChanged(null);
        }

        public static void Forget(long id) { lock (items) items.RemoveAll(x => x.Id == id); }
        public static void ForgetAll() { lock (items) { items.Clear(); keys.Clear(); } }

        // Windows' list with the phone's entries mixed in by time.
        public static List<NotificationInfo> Merge(IEnumerable<NotificationInfo> windows)
        {
            var all = windows.Where(x => x.Id >= 0).ToList();
            lock (items)
            {
                if (items.Count == 0) return all;
                all.AddRange(items);
            }
            return all.OrderByDescending(x => x.Time).ToList();
        }

        public static int SelfTest(string outFile)
        {
            var lines = new List<string>();
            lines.AddRange(PhoneLinkBt.SelfTest());
            lines.AddRange(PhoneLinkAncs.SelfTest());
            File.WriteAllLines(outFile, lines);
            return lines.Any(l => l.StartsWith("FAIL")) ? 1 : 0;
        }
    }
}
