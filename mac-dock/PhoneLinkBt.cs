// Android notifications over Bluetooth: the companion app (android-companion\) connects to this RFCOMM service
// and sends one JSON object per line. Only the phone chosen in Settings, paired and encrypted, is listened to.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Foundation;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace MacDock
{
    static class PhoneLinkBt
    {
        // Must match NotifService.SERVICE in the app.
        static readonly Guid ServiceId = new Guid("6d616364-6f63-4b01-9a3e-70686f6e6531");
        const int MaxLine = 65536;

        static readonly object gate = new object();
        static RfcommServiceProvider provider;
        static StreamSocketListener listener;
        static StreamSocket current;
        static string status = "Not connected";

        public static string Status { get { return status; } }
        public static string Address { get { return SetCfg.Get("phone-notifs-android-addr"); } }
        public static string DeviceName { get { return SetCfg.Get("phone-notifs-android-name"); } }

        static void Say(string text) { if (status == text) return; status = text; PhoneLink.RaiseChanged(); }

        public static void Start()
        {
            lock (gate)
            {
                if (provider != null || Address == null) return;
                try
                {
                    Open();
                    Program.Log("android: waiting for the phone");
                    Say("Waiting for the phone");
                }
                catch (Exception ex)
                {
                    Program.Log("android: " + ex.Message);
                    Close();
                    Say("Turn Bluetooth on, then Refresh");
                }
            }
        }

        static void Open()
        {
            provider = WinRt.Wait(RfcommServiceProvider.CreateAsync(RfcommServiceId.FromUuid(ServiceId)));
            listener = new StreamSocketListener();
            listener.ConnectionReceived += Received;
            IAsyncAction bind = listener.BindServiceNameAsync(provider.ServiceId.AsString(), SocketProtectionLevel.BluetoothEncryptionWithAuthentication);
            for (int i = 0; bind.Status == AsyncStatus.Started && i < 1000; i++) Thread.Sleep(10);
            if (bind.Status != AsyncStatus.Completed) throw new IOException("could not open the Bluetooth service");
            provider.StartAdvertising(listener);
        }

        static void Close()
        {
            try { if (provider != null) provider.StopAdvertising(); } catch { }
            try { if (listener != null) listener.Dispose(); } catch { }
            try { if (current != null) current.Dispose(); } catch { }
            provider = null; listener = null; current = null;
        }

        public static void Stop()
        {
            lock (gate) Close();
            Say("Not connected");
        }

        static string Digits(string address) { return new string((address ?? "").Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant(); }

        static void Received(StreamSocketListener sender, StreamSocketListenerConnectionReceivedEventArgs args)
        {
            StreamSocket socket = args.Socket;
            try
            {
                if (Digits(socket.Information.RemoteHostName.CanonicalName) != Digits(Address)) { Program.Log("android: a device that is not the chosen phone was refused"); socket.Dispose(); return; }
                lock (gate)
                {
                    if (sender != listener) { socket.Dispose(); return; }
                    if (current != null) current.Dispose();
                    current = socket;
                }
                new Thread(() => Read(socket)) { IsBackground = true, Name = "MacDock Android" }.Start();
            }
            catch (Exception ex) { Program.Log("android: " + ex.Message); socket.Dispose(); }
        }

        static void Read(StreamSocket socket)
        {
            string phone = DeviceName ?? "Android";
            try
            {
                Say("Connected");
                Program.Log("android: phone connected");
                using (var reader = new DataReader(socket.InputStream))
                using (var done = new AutoResetEvent(false))
                {
                    reader.InputStreamOptions = InputStreamOptions.Partial;
                    var line = new MemoryStream();
                    while (true)
                    {
                        var load = reader.LoadAsync(4096);
                        load.Completed = (op, s) => { try { done.Set(); } catch (ObjectDisposedException) { } };
                        // The app pings every 30 s: silence for longer means the link is gone.
                        if (!done.WaitOne(90000) || load.Status != AsyncStatus.Completed || load.GetResults() == 0) break;
                        var bytes = new byte[reader.UnconsumedBufferLength];
                        reader.ReadBytes(bytes);
                        foreach (byte b in bytes)
                        {
                            if (b != '\n') { line.WriteByte(b); if (line.Length > MaxLine) return; continue; }
                            Message m = Parse(Encoding.UTF8.GetString(line.ToArray()));
                            line.SetLength(0);
                            if (m == null) continue;
                            if (m.Type == "hello") { if (m.Title.Length > 0) phone = m.Title; }
                            else if (m.Type == "gone") PhoneLink.Gone("bt:" + m.Key);
                            else PhoneLink.Post("bt:" + m.Key, m.App, phone, m.Title, m.Body, m.Time, !m.Silent);
                        }
                    }
                }
            }
            catch (Exception ex) { Program.Log("android: " + ex.Message); }
            finally
            {
                bool mine;
                lock (gate) { mine = current == socket; if (mine) current = null; }
                try { socket.Dispose(); } catch { }
                if (mine) Say("Waiting for the phone");
            }
        }

        sealed class Message { public string Type, Key, App, Title, Body; public DateTime Time; public bool Silent; }

        static string Str(Dictionary<string, object> d, string key, int max)
        {
            object v;
            string s = d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : "";
            return s.Length > max ? s.Substring(0, max) : s;
        }

        // For "hello" the phone's name is returned in Title. Null: nothing to do (pings, bad lines).
        static Message Parse(string line)
        {
            Dictionary<string, object> d;
            try { d = new JavaScriptSerializer { MaxJsonLength = MaxLine, RecursionLimit = 8 }.DeserializeObject(line) as Dictionary<string, object>; }
            catch { return null; }
            if (d == null) return null;
            var m = new Message { Type = Str(d, "t", 8), Key = Str(d, "key", 300), App = Str(d, "app", 60), Title = Str(d, "title", 200), Body = Str(d, "text", 2000), Time = DateTime.Now };
            if (m.Type == "hello") { m.Title = Str(d, "name", 60); return m; }
            if (m.Key.Length == 0) return null;
            if (m.Type == "gone") return m;
            if (m.Type != "n" || (m.Title.Length == 0 && m.Body.Length == 0)) return null;
            if (m.App.Length == 0) m.App = "Android";
            m.Silent = Str(d, "silent", 5).Equals("true", StringComparison.OrdinalIgnoreCase);
            long ms;
            if (long.TryParse(Str(d, "time", 20), out ms) && ms > 0 && ms < 4102444800000L)
                m.Time = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime();
            return m;
        }

        public static IEnumerable<string> SelfTest()
        {
            var r = new List<string>();
            Action<string, bool> check = (name, ok) => r.Add((ok ? "ok   " : "FAIL ") + name);
            Message m = Parse("{\"t\":\"n\",\"key\":\"0|a\",\"app\":\"WhatsApp\",\"title\":\"Sam\",\"text\":\"hi\",\"time\":1700000000000,\"silent\":true}");
            check("android notification", m != null && m.App == "WhatsApp" && m.Title == "Sam" && m.Body == "hi" && m.Silent && m.Time.Year == 2023);
            check("android hello", Parse("{\"t\":\"hello\",\"name\":\"Pixel\"}").Title == "Pixel");
            check("android gone", Parse("{\"t\":\"gone\",\"key\":\"k\"}").Type == "gone");
            check("android ping and bad line", Parse("{\"t\":\"ping\"}") == null && Parse("{oops") == null);
            check("android address", Digits("(aa:bb:cc:00:11:22)") == "AABBCC001122");
            // Needs this PC's Bluetooth: opens the service for a moment.
            try { Open(); check("android Bluetooth service opens", true); }
            catch (Exception ex) { check("android Bluetooth service opens: " + ex.Message, false); }
            finally { Close(); }
            return r;
        }
    }
}
