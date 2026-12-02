// The photographs offered for download. MacDock ships only their list (photos\catalog.tsv: names, photographers,
// addresses) and tiny previews; a picture is fetched over HTTPS only when the user presses Download, can be cancelled
// and resumed (.part + Range), and is kept in <install folder>\wallpapers\photos. Photographs an earlier version put
// in <install folder>\photos keep working.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace MacDock
{
    static class WpStore
    {
        public enum State { None, Queued, Downloading, Paused, Failed, Ready }

        public sealed class Photo
        {
            public string File, Title, Group, Set, Moment, By, Page, Licence, Url, Alt, Thumb, Error; // Alt: the 3840 px copy, taken when the original is refused. Thumb: address of a small preview, for pictures shipped without one
            public long Bytes, Done, Total;
            public float[] Crop; // part of the downloaded picture that is used (x0, y0, x1, y1), or null: all of it
            internal bool Queued, Busy, Failed, Received; // Received: all bytes are here, its download slot is free
            internal CancellationTokenSource Stop;

            public State Now
            {
                get
                {
                    if (Busy) return State.Downloading;
                    if (Queued) return State.Queued;
                    if (Has(this)) return State.Ready;
                    if (Failed) return State.Failed;
                    return System.IO.File.Exists(Part(this)) ? State.Paused : State.None;
                }
            }

            public int Percent
            {
                get { long all = Total > 0 ? Total : Bytes, got = Done; if (!Busy && System.IO.File.Exists(Part(this))) got = new FileInfo(Part(this)).Length; return all > 0 ? (int)Math.Max(0, Math.Min(99, got * 100 / all)) : 0; }
            }
        }

        public static string Dir { get { return WpPlace.Folder(WpPlace.Photos); } }
        static string Shipped { get { return Path.Combine(AppPaths.ExeDir, "photos"); } }
        static string Saved(Photo p) { return Path.Combine(Dir, p.File); }
        static string Part(Photo p) { return Saved(p) + ".part"; }

        public static bool Has(Photo p) { return WpPlace.Find(WpPlace.Photos, p.File) != null; }
        public static string PathOf(Photo p) { return WpPlace.Find(WpPlace.Photos, p.File) ?? Saved(p); }
        public static string Preview(Photo p)
        {
            string shipped = Path.Combine(Shipped, "thumbs", p.File);
            return p.Thumb == null || System.IO.File.Exists(shipped) ? shipped : Path.Combine(WpPlace.DefaultRoot, "previews", p.File);
        }

        public static bool LoadingPreviews { get; private set; }
        static readonly Queue<Photo> previews = new Queue<Photo>();

        // The small previews of pictures that ship without one: fetched one after another, only when the user asks.
        public static void LoadPreviews(IEnumerable<Photo> wanted)
        {
            lock (gate)
            {
                foreach (Photo p in wanted) if (!previews.Contains(p)) previews.Enqueue(p);
                if (LoadingPreviews || previews.Count == 0) return;
                LoadingPreviews = true;
            }
            Tell();
            Task.Run(async () =>
            {
                int done = 0;
                try
                {
                    for (;;)
                    {
                        Photo p;
                        lock (gate) { if (previews.Count == 0) { LoadingPreviews = false; break; } p = previews.Dequeue(); }
                        if (p.Thumb == null || System.IO.File.Exists(Preview(p))) continue;
                        try
                        {
                            var address = new Uri(p.Thumb);
                            Allowed(address);
                            byte[] data;
                            using (var stop = new CancellationTokenSource(30000))
                            using (HttpResponseMessage reply = await Client().GetAsync(address, stop.Token))
                            {
                                reply.EnsureSuccessStatusCode();
                                data = await reply.Content.ReadAsByteArrayAsync();
                            }
                            if (data.Length > 400000) continue;
                            using (var ms = new MemoryStream(data)) using (new Bitmap(ms)) { } // really a picture
                            Directory.CreateDirectory(Path.GetDirectoryName(Preview(p)));
                            System.IO.File.WriteAllBytes(Preview(p), data);
                            if (++done % 8 == 0) Tell();
                            await Task.Delay(120);
                        }
                        catch (Exception ex) { Program.Log("Wallpaper preview failed: " + p.File + ": " + ex.Message); }
                    }
                }
                finally { LoadingPreviews = false; Program.Log("Wallpaper previews loaded: " + done); Tell(); }
            });
        }

        // Pictures come over HTTPS from these hosts only.
        static void Allowed(Uri address)
        {
            if (address.Scheme != "https" || (address.Host != "images.unsplash.com" && address.Host != "upload.wikimedia.org" && address.Host != "thumb.wikimedia.org")) throw new IOException("That address isn't allowed.");
        }

        static HttpClient Client()
        {
            if (client == null)
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                c.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopWallpaperGallery/1.0");
                client = c;
            }
            return client;
        }

        public static event Action Changed; // a download started, ended or was removed (raised off the UI thread)

        static List<Photo> all;
        static readonly object gate = new object();
        static int running;

        // catalog.tsv: file, title, group, set, moment, photographer, page, licence, address, bytes, crop
        public static List<Photo> All
        {
            get
            {
                lock (gate)
                {
                    if (all != null) return all;
                    var list = new List<Photo>();
                    try
                    {
                        string file = Path.Combine(Shipped, "catalog.tsv");
                        if (System.IO.File.Exists(file))
                            foreach (string line in System.IO.File.ReadAllLines(file))
                            {
                                string[] f = line.Split('\t');
                                if (f.Length < 10 || f[0] != Path.GetFileName(f[0])) continue;
                                var p = new Photo { File = f[0], Title = f[1], Group = f[2], Set = f[3], Moment = f[4], By = f[5], Page = f[6].StartsWith("https://") ? f[6] : null, Licence = f[7], Url = f[8] };
                                long.TryParse(f[9], out p.Bytes);
                                if (f.Length > 10 && f[10].Length > 0)
                                {
                                    float[] c = Array.ConvertAll(f[10].Split(','), v => float.Parse(v, CultureInfo.InvariantCulture));
                                    if (c.Length == 4 && c[2] > c[0] && c[3] > c[1]) p.Crop = c;
                                }
                                if (f.Length > 11 && f[11].StartsWith("https://")) p.Thumb = f[11];
                                if (f.Length > 12 && f[12].StartsWith("https://")) p.Alt = f[12];
                                list.Add(p);
                            }
                    }
                    catch (Exception ex) { Program.Log(ex); }
                    return all = list;
                }
            }
        }

        static void Tell() { WpPlace.Forget(); var h = Changed; if (h != null) h(); }

        // Download or resume; four at a time (two from Wikimedia), the rest wait.
        public static void Start(IEnumerable<Photo> wanted)
        {
            lock (gate)
                foreach (Photo p in wanted)
                    if (!p.Busy && !p.Queued && !Has(p)) { p.Queued = true; p.Failed = false; p.Error = null; }
            Pump();
            Tell();
        }

        static void Pump()
        {
            lock (gate)
                foreach (Photo p in All)
                {
                    if (running >= 4) return;
                    if (!p.Queued) continue;
                    if (Wiki(p) && All.FindAll(o => o.Busy && !o.Received && Wiki(o)).Count >= 2) continue; // Wikimedia asks for restraint
                    running++;
                    p.Queued = false; p.Busy = true; p.Received = false;
                    p.Stop = new CancellationTokenSource();
                    Photo one = p;
                    CancellationToken stop = p.Stop.Token;
                    Task.Run(() => Run(one, stop));
                }
        }

        static bool Wiki(Photo p) { return p.Url.Contains(".wikimedia.org/"); }

        // Stops; what arrived stays for a later resume.
        public static void Cancel(IEnumerable<Photo> which)
        {
            lock (gate)
                foreach (Photo p in which) { p.Queued = false; if (p.Busy) p.Stop.Cancel(); }
            Tell();
        }

        public static void Delete(IEnumerable<Photo> which)
        {
            var list = new List<Photo>(which);
            Cancel(list);
            foreach (Photo p in list)
                for (int i = 0; i < 20; i++)
                {
                    try { bool had = Has(p); System.IO.File.Delete(Part(p)); foreach (string dir in WpPlace.Readable(WpPlace.Photos)) System.IO.File.Delete(Path.Combine(dir, p.File)); p.Failed = false; p.Done = p.Total = 0; if (had) Program.Log("Wallpaper deleted: " + p.File); break; }
                    catch (DirectoryNotFoundException) { break; }
                    catch (Exception ex) { if (i == 19) Program.Log(ex); else Thread.Sleep(250); } // a stopping download or the desktop still holds it
                }
            Tell();
        }

        static HttpClient client;

        static async Task Run(Photo p, CancellationToken stop)
        {
            bool crowded = false;
            try
            {
                var address = new Uri(p.Url);
                Allowed(address);
                Client();
                ServicePointManager.FindServicePoint(address).ConnectionLimit = 6; // .NET's own limit is two per host
                if (!WpPlace.ChosenReachable) throw new IOException("offline");
                Directory.CreateDirectory(Dir);
                if (p.Alt != null) System.IO.File.Delete(Part(p)); // two sources: never resume one with the other's bytes
                long from = System.IO.File.Exists(Part(p)) ? new FileInfo(Part(p)).Length : 0;
                HttpResponseMessage answer = null;
                for (int tries = 0; ; tries++)
                {
                    var ask = new HttpRequestMessage(HttpMethod.Get, address);
                    if (from > 0) ask.Headers.Range = new RangeHeaderValue(from, null);
                    var head = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    head.CancelAfter(60000);
                    answer = await client.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, head.Token);
                    if (!answer.IsSuccessStatusCode && p.Alt != null && address.AbsoluteUri != new Uri(p.Alt).AbsoluteUri)
                    {
                        Program.Log("Wallpaper original refused (" + (int)answer.StatusCode + "), taking the 3840 px copy: " + p.File);
                        answer.Dispose();
                        address = new Uri(p.Alt); Allowed(address); tries = -1;
                        continue;
                    }
                    if ((int)answer.StatusCode != 429 || tries >= 3) break;
                    // "too many requests" (Wikimedia): wait as long as it asks, then try again
                    var retry = answer.Headers.RetryAfter;
                    double seconds = retry != null && retry.Delta.HasValue ? retry.Delta.Value.TotalSeconds : 15 * (tries + 1);
                    if (seconds > 90) break; // told to stay away for minutes: say so instead of hanging
                    answer.Dispose();
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, seconds + 2)), stop);
                }
                using (HttpResponseMessage reply = answer)
                {
                    if ((int)reply.StatusCode == 416) { System.IO.File.Delete(Part(p)); throw new IOException("Click the picture again."); }
                    crowded = (int)reply.StatusCode == 429;
                    reply.EnsureSuccessStatusCode();
                    if (reply.StatusCode != HttpStatusCode.PartialContent) from = 0; // the whole file again
                    long left = reply.Content.Headers.ContentLength ?? 0;
                    p.Total = left > 0 ? from + left : p.Bytes; p.Done = from;
                    using (Stream src = await reply.Content.ReadAsStreamAsync())
                    using (var dst = new FileStream(Part(p), from > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 18, true))
                    using (stop.Register(() => src.Dispose()))
                    {
                        var buffer = new byte[1 << 18];
                        for (;;)
                        {
                            var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
                            Task<int> read = src.ReadAsync(buffer, 0, buffer.Length, stop);
                            if (await Task.WhenAny(read, Task.Delay(60000, wait.Token)) != read) { stop.ThrowIfCancellationRequested(); throw new IOException("The connection stalled."); }
                            wait.Cancel();
                            int n = await read;
                            if (n == 0) break;
                            await dst.WriteAsync(buffer, 0, n, stop);
                            p.Done += n;
                        }
                    }
                    if (left > 0 && p.Done < p.Total) throw new IOException("The download ended early.");
                }
                lock (gate) { p.Received = true; running--; } // the next download starts while this one is cropped
                Pump();
                Finish(p);
                Program.Log("Wallpaper downloaded: " + p.File + " " + p.Done + " bytes");
            }
            catch (Exception ex)
            {
                if (!stop.IsCancellationRequested)
                {
                    p.Failed = true;
                    Program.Log("Wallpaper download failed: " + p.File + ": " + ex.Message);
                    p.Error = crowded ? "The photo site is busy. Wait a few minutes, then click the picture again."
                        : WpPlace.ChosenReachable ? "Couldn't download. Check the connection, then click the picture again." : "The download location is offline. Reconnect it or choose another.";
                    Program.Log(ex);
                }
            }
            finally
            {
                lock (gate) { p.Busy = false; if (!p.Received) running--; }
                Pump();
                Tell();
            }
        }

        // Checks the picture and, when the list says so, cuts it to its frame at 4K.
        static void Finish(Photo p)
        {
            string part = Part(p), done = Saved(p);
            bool cut;
            try
            {
                using (var src = new Bitmap(part))
                {
                    cut = p.Crop != null;
                    if (cut)
                        using (var b = new Bitmap(3840, 2160, PixelFormat.Format24bppRgb))
                        {
                            using (var g = Graphics.FromImage(b))
                            using (var edges = new ImageAttributes())
                            {
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                edges.SetWrapMode(WrapMode.TileFlipXY);
                                float x = p.Crop[0] * src.Width, y = p.Crop[1] * src.Height;
                                g.DrawImage(src, new Rectangle(0, 0, b.Width, b.Height), x, y, p.Crop[2] * src.Width - x, p.Crop[3] * src.Height - y, GraphicsUnit.Pixel, edges);
                            }
                            using (var q = new EncoderParameters(1))
                            {
                                q.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
                                b.Save(done + ".tmp", Array.Find(ImageCodecInfo.GetImageEncoders(), c => c.FormatID == ImageFormat.Jpeg.Guid), q);
                            }
                        }
                }
            }
            catch (ArgumentException) { System.IO.File.Delete(part); throw new IOException("The file isn't a picture."); }
            if (System.IO.File.Exists(done)) System.IO.File.Delete(done);
            if (cut) { System.IO.File.Move(done + ".tmp", done); System.IO.File.Delete(part); }
            else System.IO.File.Move(part, done);
        }
    }
}
