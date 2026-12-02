// MacDock's own task manager, in the style of macOS Activity Monitor: glass window (live blur + soft rim), tabs for CPU /
// Memory / Disk / Network, a sortable process table with icons, a live graph strip, search, and Quit / Force Quit with a confirm.
// Opened by the CPU / RAM readouts in the menu bar ("Use MacDock Task Manager" in Settings, @taskmgr-own).
// Native APIs only (ToolHelp, GetProcessTimes, GetProcessMemoryInfo, GetProcessIoCounters, NetworkInterface). Nothing runs
// while the window is closed; while open, one light sample per second on a worker thread.
// C# 5 only (the build uses /langversion:5).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MacDock
{
    sealed class TmRow
    {
        public int Pid, Threads, Session;
        public string Name = "", Path = "";
        public double Cpu, ReadBps, WriteBps, Gpu;
        public long Mem, Priv, ReadTot, WriteTot, GpuMem;
        public string GpuName = "";
    }

    sealed class GpuInfo
    {
        public string Luid = "", Name = "", Driver = "", Kind = "";
        public long Vram, Shared, UsedDedicated, UsedShared;
        public double Load;
    }

    sealed class ProcResult
    {
        public List<GpuInfo> Gpus = new List<GpuInfo>();
        public List<TmRow> Procs = new List<TmRow>(), Nets = new List<TmRow>();
        public double SysCpu, TotRd, TotWr, NetDn, NetUp;
        public int Threads;
        public long PhysTotal, PhysAvail, CommitUsed, CommitLimit;
        public int MemLoad;
        public double GpuTotal; public long GpuMemTotal; public string GpuAdapters = ""; public bool GpuOk;
    }

    // Reads the process list off the UI thread. Owns the previous readings used for rates.
    sealed class ProcSampler
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PE32
        {
            public uint dwSize, cntUsage, pid; public UIntPtr heap; public uint module, cntThreads, parent; public int pri; public uint flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string exe;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct PMC
        {
            public uint cb, faults; public UIntPtr peak, work, qpp, qp, qnpp, qnp, page, peakPage, priv;
        }
        [StructLayout(LayoutKind.Sequential)] struct IOC { public ulong rOps, wOps, oOps, rBytes, wBytes, oBytes; }
        [StructLayout(LayoutKind.Sequential)]
        struct MEMEX { public uint len, load; public ulong phys, availPhys, page, availPage, virt, availVirt, ext; }

        [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr s, ref PE32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr s, ref PE32 e);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long c, out long e, out long k, out long u);
        [DllImport("kernel32.dll")] static extern bool K32GetProcessMemoryInfo(IntPtr h, out PMC m, uint cb);
        [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr h, out IOC c);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder sb, ref int len);
        [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(uint pid, out uint sid);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMEX m);

        struct Prev { public long Cpu; public ulong Rd, Wr; }
        readonly Dictionary<int, Prev> prev = new Dictionary<int, Prev>();
        readonly Dictionary<string, long[]> nets = new Dictionary<string, long[]>();
        readonly int cpus = Environment.ProcessorCount;
        long lastStamp, lastIdle, lastKernel, lastUser;

        public ProcResult Sample()
        {
            var res = new ProcResult();
            long now = Stopwatch.GetTimestamp();
            double dt100 = lastStamp == 0 ? 0 : (now - lastStamp) * 1e7 / Stopwatch.Frequency, dtSec = dt100 / 1e7;
            lastStamp = now;

            long idle, kernel, user;
            if (GetSystemTimes(out idle, out kernel, out user))
            {
                long total = (kernel - lastKernel) + (user - lastUser);
                if (lastKernel != 0 && total > 0) res.SysCpu = Math.Max(0, Math.Min(100, 100.0 - (idle - lastIdle) * 100.0 / total));
                lastIdle = idle; lastKernel = kernel; lastUser = user;
            }
            var mem = new MEMEX { len = (uint)Marshal.SizeOf(typeof(MEMEX)) };
            if (GlobalMemoryStatusEx(ref mem))
            {
                res.MemLoad = (int)mem.load; res.PhysTotal = (long)mem.phys; res.PhysAvail = (long)mem.availPhys;
                res.CommitLimit = (long)mem.page; res.CommitUsed = (long)(mem.page - mem.availPage);
            }

            IntPtr snap = CreateToolhelp32Snapshot(2, 0);
            if (snap == new IntPtr(-1)) return res;
            var next = new Dictionary<int, Prev>();
            var e = new PE32 { dwSize = (uint)Marshal.SizeOf(typeof(PE32)) };
            bool ok = Process32FirstW(snap, ref e);
            while (ok)
            {
                int pid = (int)e.pid;
                if (pid != 0)
                {
                    var r = new TmRow { Pid = pid, Threads = (int)e.cntThreads };
                    string nm = e.exe ?? "";
                    r.Name = nm.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? nm.Substring(0, nm.Length - 4) : nm;
                    var pv = new Prev();
                    IntPtr h = OpenProcess(0x1000, false, pid);
                    if (h != IntPtr.Zero)
                    {
                        long c, x, k, u;
                        if (GetProcessTimes(h, out c, out x, out k, out u))
                        {
                            pv.Cpu = k + u; Prev p;
                            if (dt100 > 0 && prev.TryGetValue(pid, out p)) r.Cpu = Math.Max(0, Math.Min(100, (pv.Cpu - p.Cpu) * 100.0 / (dt100 * cpus)));
                        }
                        PMC m;
                        if (K32GetProcessMemoryInfo(h, out m, (uint)Marshal.SizeOf(typeof(PMC)))) { r.Mem = (long)(ulong)m.work; r.Priv = (long)(ulong)m.priv; }
                        IOC io;
                        if (GetProcessIoCounters(h, out io))
                        {
                            pv.Rd = io.rBytes; pv.Wr = io.wBytes; r.ReadTot = (long)io.rBytes; r.WriteTot = (long)io.wBytes;
                            Prev p;
                            if (dtSec > 0 && prev.TryGetValue(pid, out p))
                            {
                                if (io.rBytes >= p.Rd) r.ReadBps = (io.rBytes - p.Rd) / dtSec;
                                if (io.wBytes >= p.Wr) r.WriteBps = (io.wBytes - p.Wr) / dtSec;
                            }
                        }
                        var sb = new StringBuilder(520); int len = sb.Capacity;
                        if (QueryFullProcessImageNameW(h, 0, sb, ref len)) r.Path = sb.ToString();
                        CloseHandle(h);
                    }
                    uint sid; if (ProcessIdToSessionId((uint)pid, out sid)) r.Session = (int)sid;
                    next[pid] = pv;
                    res.Procs.Add(r);
                    res.Threads += r.Threads; res.TotRd += r.ReadBps; res.TotWr += r.WriteBps;
                }
                ok = Process32NextW(snap, ref e);
            }
            CloseHandle(snap);
            prev.Clear(); foreach (var kv in next) prev[kv.Key] = kv.Value;

            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    IPv4InterfaceStatistics st = ni.GetIPv4Statistics();
                    var r = new TmRow { Pid = -1 - res.Nets.Count, Name = ni.Name, ReadTot = st.BytesReceived, WriteTot = st.BytesSent };
                    long[] pn;
                    if (dtSec > 0 && nets.TryGetValue(ni.Id, out pn))
                    {
                        if (st.BytesReceived >= pn[0]) r.ReadBps = (st.BytesReceived - pn[0]) / dtSec;
                        if (st.BytesSent >= pn[1]) r.WriteBps = (st.BytesSent - pn[1]) / dtSec;
                    }
                    nets[ni.Id] = new[] { st.BytesReceived, st.BytesSent };
                    res.Nets.Add(r); res.NetDn += r.ReadBps; res.NetUp += r.WriteBps;
                }
            }
            catch { }
            if (WantGpu) { try { Gpu(res); } catch (Exception ex) { Program.Log("Task manager GPU read failed: " + ex.Message); } }
            return res;
        }

        // ---- GPU: Windows' own "GPU Engine" and "GPU Process Memory" performance counters, read only while the GPU tab is open ----
        public volatile bool WantGpu;
        readonly Dictionary<string, System.Diagnostics.CounterSample> gpuPrev = new Dictionary<string, System.Diagnostics.CounterSample>();
        Dictionary<string, GpuInfo> adapters; // "0xHIGH_0xLOW" -> adapter details (from the DirectX registry keys)

        static string Luid(string[] p) { return p.Length > 4 ? p[3] + "_" + p[4] : ""; }

        static long Qword(object o) { return o is long ? (long)o : o is int ? (int)o : 0; }

        void LoadAdapters()
        {
            adapters = new Dictionary<string, GpuInfo>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\DirectX"))
                {
                    if (k == null) return;
                    foreach (string sub in k.GetSubKeyNames())
                        using (var s = k.OpenSubKey(sub))
                        {
                            if (s == null) continue;
                            object l = s.GetValue("AdapterLuid"), d = s.GetValue("Description");
                            if (!(l is long) || !(d is string)) continue;
                            long luid = (long)l, dv = Qword(s.GetValue("DriverVersion"));
                            var gi = new GpuInfo { Name = (string)d, Vram = Qword(s.GetValue("DedicatedVideoMemory")), Shared = Qword(s.GetValue("SharedSystemMemory")) };
                            gi.Luid = "0x" + ((uint)(luid >> 32)).ToString("X8") + "_0x" + ((uint)luid).ToString("X8");
                            gi.Driver = dv == 0 ? "" : ((dv >> 48) & 0xFFFF) + "." + ((dv >> 32) & 0xFFFF) + "." + ((dv >> 16) & 0xFFFF) + "." + (dv & 0xFFFF);
                            gi.Kind = gi.Name.IndexOf("Basic Render", StringComparison.OrdinalIgnoreCase) >= 0 ? "Software" : gi.Vram < 1024L * 1024 * 1024 ? "Integrated" : "Discrete";
                            adapters[gi.Luid] = gi;
                        }
                }
            }
            catch { }
        }

        string AdapterName(string luid)
        {
            GpuInfo n;
            return adapters != null && adapters.TryGetValue(luid, out n) ? n.Name : "GPU";
        }

        void Gpu(ProcResult res)
        {
            if (adapters == null) LoadAdapters();
            if (!System.Diagnostics.PerformanceCounterCategory.Exists("GPU Engine")) return;
            var byPid = new Dictionary<int, TmRow>();
            foreach (TmRow r in res.Procs) byPid[r.Pid] = r;
            var perPidLuid = new Dictionary<string, double>(); // pid|luid -> utilization
            var perLuid = new Dictionary<string, double>();
            var cat = new System.Diagnostics.PerformanceCounterCategory("GPU Engine");
            var data = cat.ReadCategory();
            System.Diagnostics.InstanceDataCollection util = data["Utilization Percentage"];
            var seen = new HashSet<string>();
            if (util != null)
                foreach (System.Diagnostics.InstanceData inst in util.Values)
                {
                    seen.Add(inst.InstanceName);
                    System.Diagnostics.CounterSample prevS;
                    System.Diagnostics.CounterSample cur = inst.Sample;
                    if (!gpuPrev.TryGetValue(inst.InstanceName, out prevS)) { gpuPrev[inst.InstanceName] = cur; continue; }
                    gpuPrev[inst.InstanceName] = cur;
                    float v = System.Diagnostics.CounterSample.Calculate(prevS, cur);
                    if (v <= 0) continue;
                    string[] p = inst.InstanceName.Split('_'); int pid;
                    if (p.Length < 5 || !int.TryParse(p[1], out pid)) continue;
                    string luid = Luid(p), key = pid + "|" + luid; double o;
                    perPidLuid[key] = (perPidLuid.TryGetValue(key, out o) ? o : 0) + v;
                    perLuid[luid] = (perLuid.TryGetValue(luid, out o) ? o : 0) + v;
                }
            var gone = new List<string>(); foreach (string k in gpuPrev.Keys) if (!seen.Contains(k)) gone.Add(k);
            foreach (string k in gone) gpuPrev.Remove(k);
            foreach (var kv in perPidLuid)
            {
                int bar = kv.Key.IndexOf('|'); int pid = int.Parse(kv.Key.Substring(0, bar)); string luid = kv.Key.Substring(bar + 1);
                TmRow r; if (!byPid.TryGetValue(pid, out r)) continue;
                double v = Math.Min(100, kv.Value);
                if (v > r.Gpu) { r.Gpu = v; r.GpuName = AdapterName(luid); }
            }
            foreach (double v in perLuid.Values) res.GpuTotal = Math.Max(res.GpuTotal, Math.Min(100, v));
            // dedicated GPU memory per process
            if (System.Diagnostics.PerformanceCounterCategory.Exists("GPU Process Memory"))
            {
                var mem = new System.Diagnostics.PerformanceCounterCategory("GPU Process Memory").ReadCategory()["Dedicated Usage"];
                if (mem != null)
                    foreach (System.Diagnostics.InstanceData inst in mem.Values)
                    {
                        string[] p = inst.InstanceName.Split('_'); int pid; TmRow r;
                        if (p.Length < 5 || !int.TryParse(p[1], out pid)) continue;
                        long b = inst.RawValue; if (b <= 0) continue;
                        res.GpuMemTotal += b;
                        if (byPid.TryGetValue(pid, out r))
                        {
                            r.GpuMem += b;
                            if (r.GpuName.Length == 0) r.GpuName = AdapterName(Luid(p));
                        }
                    }
            }
            // per adapter: video memory in use (the adapter's own counters), and its load
            var usedDed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var usedSh = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (System.Diagnostics.PerformanceCounterCategory.Exists("GPU Adapter Memory"))
            {
                var am = new System.Diagnostics.PerformanceCounterCategory("GPU Adapter Memory").ReadCategory();
                if (am["Dedicated Usage"] != null)
                    foreach (System.Diagnostics.InstanceData inst in am["Dedicated Usage"].Values) { string[] p = inst.InstanceName.Split('_'); if (p.Length > 2) usedDed[p[1] + "_" + p[2]] = inst.RawValue; }
                if (am["Shared Usage"] != null)
                    foreach (System.Diagnostics.InstanceData inst in am["Shared Usage"].Values) { string[] p = inst.InstanceName.Split('_'); if (p.Length > 2) usedSh[p[1] + "_" + p[2]] = inst.RawValue; }
            }
            long inUse = 0;
            foreach (GpuInfo a in adapters.Values)
            {
                var c = new GpuInfo { Luid = a.Luid, Name = a.Name, Driver = a.Driver, Kind = a.Kind, Vram = a.Vram, Shared = a.Shared };
                double ld; if (perLuid.TryGetValue(a.Luid, out ld)) c.Load = Math.Min(100, ld);
                long u; if (usedDed.TryGetValue(a.Luid, out u)) { c.UsedDedicated = u; inUse += u; }
                if (usedSh.TryGetValue(a.Luid, out u)) c.UsedShared = u;
                res.Gpus.Add(c);
            }
            if (inUse > 0) res.GpuMemTotal = inUse;
            var names = new List<string>(); foreach (GpuInfo a in adapters.Values) if (!names.Contains(a.Name)) names.Add(a.Name);
            res.GpuAdapters = string.Join("\n", names.ToArray());
            res.GpuOk = true;
        }
    }

    sealed class TaskMgr : Form
    {
        // ---------- opening ----------
        static TaskMgr inst;
        static volatile IntPtr handleCache; // read by the genie thread, which may not touch the form itself
        public static IntPtr WindowHandle { get { return handleCache; } }
        public static bool Enabled { get { return SetCfg.GetBool("taskmgr-own", true); } }

        // GDI's first use of a font takes about 2 s on a PC with thousands of fonts, which left the first opening blank.
        // Paying it on a background thread after startup lets the first frame draw at once.
        public static void PrewarmFonts(int delayMs)
        {
            var fonts = new[] { (Font)Typography.Body().Clone(), (Font)Typography.Secondary().Clone(), (Font)Typography.Heading().Clone(), (Font)Typography.Label().Clone() };
            var th = new Thread(() =>
            {
                try
                {
                    Thread.Sleep(delayMs);
                    using (var b = new Bitmap(200, 40))
                    using (var g = Graphics.FromImage(b))
                        foreach (Font f in fonts) { TextRenderer.DrawText(g, "Activity Monitor 0123456789 % — … ·", f, Point.Empty, Color.Black); f.Dispose(); }
                }
                catch (Exception ex) { Program.Log(ex); }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            th.Start();
        }

        // The menu bar readouts open this; with the setting off they open Windows' Task Manager as before.
        public static void Open(int tab)
        {
            if (!Enabled) { try { Process.Start("taskmgr.exe"); } catch { } return; }
            try
            {
                if (inst == null || inst.IsDisposed) { inst = new TaskMgr(); inst.Prime(); }
                inst.PickTab(tab);
                if (!inst.Visible) inst.Show();
                if (inst.WindowState == FormWindowState.Minimized) inst.WindowState = FormWindowState.Normal;
                inst.Activate();
            }
            catch (Exception ex)
            {
                Program.Log("Task manager failed, opening Windows' own: " + ex.Message);
                try { Process.Start("taskmgr.exe"); } catch { }
            }
        }

        // ---------- native ----------
        [StructLayout(LayoutKind.Sequential)] struct TRACKMOUSE { public uint cb, flags; public IntPtr hwnd; public uint hover; }
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSE t);
        int pressedCap = -1;
        [StructLayout(LayoutKind.Sequential)] struct GRect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out GRect r);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out GRect r, int size);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

        // ---------- columns ----------
        sealed class Col
        {
            public string Title; public int W; public Func<TmRow, string> Text; public Func<TmRow, double> Key;
            public Col(string t, int w, Func<TmRow, string> text, Func<TmRow, double> key) { Title = t; W = w; Text = text; Key = key; }
        }

        static string Bytes(double b)
        {
            if (b < 1024) return ((long)b) + " B";
            string[] u = { "KB", "MB", "GB", "TB" }; int i = -1;
            do { b /= 1024; i++; } while (b >= 1024 && i < 3);
            return b.ToString(b < 10 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture) + " " + u[i];
        }
        static string Rate(double b) { return b < 1 ? "0 B/s" : Bytes(b) + "/s"; }

        static Col NameCol = new Col("Process Name", 0, r => r.Name, null);
        static Col PidCol = new Col("PID", 92, r => r.Pid.ToString(), r => r.Pid);
        static Col ThrCol = new Col("Threads", 80, r => r.Threads.ToString(), r => r.Threads);

        static readonly Col[][] tabCols =
        {
            new[] { NameCol, new Col("% CPU", 80, r => r.Cpu.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), r => r.Cpu), ThrCol, PidCol },
            new[] { NameCol, new Col("Memory", 100, r => Bytes(r.Mem), r => r.Mem), new Col("Private", 100, r => Bytes(r.Priv), r => r.Priv), ThrCol, PidCol },
            new[] { NameCol, new Col("Read/s", 100, r => Rate(r.ReadBps), r => r.ReadBps), new Col("Written/s", 100, r => Rate(r.WriteBps), r => r.WriteBps),
                    new Col("Bytes Read", 100, r => Bytes(r.ReadTot), r => r.ReadTot), new Col("Bytes Written", 110, r => Bytes(r.WriteTot), r => r.WriteTot), PidCol },
            new[] { NameCol, new Col("Received/s", 110, r => Rate(r.ReadBps), r => r.ReadBps), new Col("Sent/s", 100, r => Rate(r.WriteBps), r => r.WriteBps),
                    new Col("Received", 100, r => Bytes(r.ReadTot), r => r.ReadTot), new Col("Sent", 100, r => Bytes(r.WriteTot), r => r.WriteTot) },
            new[] { NameCol, new Col("% GPU", 80, r => r.Gpu > 0 ? r.Gpu.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "0.0", r => r.Gpu),
                    new Col("GPU", 290, r => r.GpuName.Length > 0 ? r.GpuName : "—", r => r.GpuName.Length), new Col("GPU Memory", 130, r => r.GpuMem > 0 ? Bytes(r.GpuMem) : "—", r => r.GpuMem), PidCol }
        };
        static readonly string[] tabNames = { "CPU", "Memory", "Disk", "Network", "GPU" };
        const int Tabs = 5;

        // ---------- state ----------
        readonly ProcSampler sampler = new ProcSampler();
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly System.Windows.Forms.Timer glide = new System.Windows.Forms.Timer { Interval = 8 };
        readonly TextBox search = new TextBox { BorderStyle = BorderStyle.None };
        static readonly Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>(); // kept between openings, so a reopened window has them at once
        static Bitmap genericIcon;
        ProcResult last = new ProcResult();
        List<TmRow> view = new List<TmRow>();
        readonly List<float> hCpu = new List<float>(), hRam = new List<float>(), hRd = new List<float>(), hWr = new List<float>(), hDn = new List<float>(), hUp = new List<float>();
        int tab;
        readonly int[] sortCol = { 1, 1, 1, 1, 1 };
        readonly bool[] sortDesc = { true, true, true, true, true };
        readonly List<float> hGpu = new List<float>();
        readonly int[] tabW = new int[Tabs];
        Bitmap tableBmp;

        // ---------- overlay scroll bar, macOS style: thin, appears while scrolling, widens on hover, draggable ----------
        float sbAlpha; bool sbHover, sbDrag; float sbGrab; int sbLast;
        readonly System.Windows.Forms.Timer sbTimer = new System.Windows.Forms.Timer { Interval = 15 };
        bool SbNeeded { get { return tableR.Height > 0 && view.Count * RowH > tableR.Height; } }
        Rectangle SbZone() { return new Rectangle(tableR.Right - P(16), tableR.Y, P(16), tableR.Height); }

        RectangleF SbThumb()
        {
            float content = view.Count * RowH, viewH = tableR.Height, track = viewH - P(6);
            float th = Math.Max(P(30), track * viewH / content), max = Math.Max(1f, content - viewH);
            float ty = tableR.Y + P(3) + (track - th) * (scroll / max);
            float w = sbHover || sbDrag ? P(9) : P(6);
            return new RectangleF(tableR.Right - w - P(3), ty, w, th);
        }

        void SbPoke() { sbLast = Environment.TickCount; sbAlpha = 1; if (!sbTimer.Enabled) sbTimer.Start(); }

        void SbTick()
        {
            bool hold = sbHover || sbDrag || unchecked(Environment.TickCount - sbLast) < 800;
            if (!hold) sbAlpha -= 0.07f;
            if (sbAlpha <= 0) { sbAlpha = 0; sbTimer.Stop(); }
            Invalidate(SbZone());
        }

        void DrawScrollbar(Graphics g)
        {
            if (!SbNeeded || sbAlpha <= 0.01f) return;
            RectangleF t = SbThumb();
            int a = (int)(255 * sbAlpha * (sbHover || sbDrag ? 0.55f : 0.4f));
            using (var gp = Round(t, t.Width / 2f)) using (var b = new SolidBrush(Theme.Light ? Color.FromArgb(a, 0, 0, 0) : Color.FromArgb(a, 255, 255, 255))) g.FillPath(b, gp);
        }

        Bitmap TableBuffer()
        {
            if (tableBmp == null || tableBmp.Width != tableR.Width || tableBmp.Height != tableR.Height)
            {
                if (tableBmp != null) tableBmp.Dispose();
                tableBmp = new Bitmap(Math.Max(1, tableR.Width), Math.Max(1, tableR.Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                tableBmp.SetResolution(DeviceDpi, DeviceDpi);
            }
            return tableBmp;
        }
        int selPid = int.MinValue, hotRow = -1;
        string hot = "";
        float scroll, scrollTarget;
        int busy, slow;
        bool lastLight;
        // confirm sheet
        string sheetText, sheetName; int sheetPid; bool sheetInfo;
        Rectangle sheetQuit, sheetForce, sheetCancel, sheetOk;
        // layout
        Rectangle tabsR, searchR, quitR, tableR, headerR, graphR, statsR;
        Rectangle[] lightsR = new Rectangle[3];
        float S { get { return DeviceDpi / 96f; } }
        int P(float v) { return (int)Math.Round(v * S); }
        int ToolH { get { return P(56); } }
        int HdrH { get { return P(26); } }
        int RowH { get { return P(26); } }
        // The GPU tab lists every adapter (name, kind, memory, driver), so its strip grows with their number.
        int BottomH
        {
            get
            {
                if (tab != 4) return P(128);
                int n = Math.Max(1, ShownGpus(last).Count), cols = GpuCols(Math.Min(P(560), ClientSize.Width * 2 / 3));
                int need = P(12 + GpuTotalsH + 4) + (n + cols - 1) / cols * P(GpuBlockH);
                return Math.Max(P(128), Math.Min(need, ClientSize.Height - ToolH - HdrH - RowH * 3));
            }
        }

        TaskMgr()
        {
            Text = "Activity Monitor";
            FormBorderStyle = FormBorderStyle.Sizable; // the native Windows title bar (minimize, maximize, close) stays on top
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            DoubleBuffered = true;
            Opacity = 0; // the open animation fades it in
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            sbTimer.Tick += (s, a) => SbTick();
            MinimumSize = new Size(P(760), P(480));
            Size = new Size(P(900), P(620));
            KeyPreview = true;
            try { Icon ai = ActivityIcon.Get(); if (ai != null) Icon = ai; } catch { }
            search.TextChanged += (s, a) => { scrollTarget = scroll = 0; Rebuild(); Invalidate(); };
            search.Font = Typography.Secondary();
            Controls.Add(search);
            tick.Tick += (s, a) => Poll();
            glide.Tick += (s, a) => Glide();
            lastLight = Theme.Light;
            Skin();
            LayoutAll();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                 // thick frame (resize + shadow), minimize and maximize boxes
                return cp;
            }
        }

        // One reading before the window first appears, so it opens with its list filled instead of flashing empty.
        void Prime()
        {
            try { last = sampler.Sample(); Push(hCpu, last.SysCpu); Push(hRam, last.MemLoad); Rebuild(); } catch { }
            // Icons for the rows on screen are loaded before the first frame, so none pop in after it (time-capped).
            var sw = Stopwatch.StartNew(); bool more = false;
            for (int i = 0; i < view.Count && i * RowH < ClientSize.Height && sw.ElapsedMilliseconds < 250; i++) { int one = 0; IconFor(view[i].Path, ref one, ref more); }
        }

        public void PickTab(int t) { if (t < 0 || t >= Tabs) t = 0; if (t != tab) { tab = t; sampler.WantGpu = tab == 4; LayoutAll(); scrollTarget = scroll = 0; Rebuild(); } Invalidate(); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            handleCache = Handle;
            try { int off = 1; DwmSetWindowAttribute(Handle, 3, ref off, 4); } catch { } // DWMWA_TRANSITIONS_FORCEDISABLED: our own fade replaces Windows' open/close transition
            try { int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
            try { int dark = Theme.Light ? 0 : 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ActiveControl = null; Focus(); // typing elsewhere must not land in the search box and empty the list
            Poll(); tick.Start();
            Refresh(); // the first frame is painted while still invisible, so the fade never shows an empty window
            StartAnim(true);
        }

        // ---------- open / close animation: like a macOS window, it grows out of 92% on opening and shrinks on closing ----------
        double fade;
        bool closing, closeNow, animOpen;
        readonly Stopwatch animSw = new Stopwatch();
        System.Windows.Forms.Timer anim;
        // A picture of the window is scaled on a click-through layer; moving the window itself would drag its blur behind.
        Bitmap popShot;
        Surface popSurface;
        NativeWindow popLayer;
        Point popAt;

        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, int flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("dwmapi.dll")] static extern int DwmFlush();

        bool MakePop()
        {
            try
            {
                GRect w, v;
                if (!GetWindowRect(Handle, out w) || DwmGetWindowAttribute(Handle, 9, out v, 16) != 0) return false;
                int fw = v.Right - v.Left, fh = v.Bottom - v.Top;
                if (fw < 40 || fh < 40) return false;
                using (var whole = new Bitmap(w.Right - w.Left, w.Bottom - w.Top, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(whole))
                    {
                        IntPtr dc = g.GetHdc();
                        bool ok = PrintWindow(Handle, dc, 2); // PW_RENDERFULLCONTENT: title bar included
                        g.ReleaseHdc(dc);
                        if (!ok) return false;
                    }
                    popShot = new Bitmap(fw, fh, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(popShot))
                    using (var round = Round(new Rectangle(0, 0, fw, fh), WindowState == FormWindowState.Maximized ? 1 : (int)(8 * S)))
                    using (var brush = new TextureBrush(whole))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        brush.TranslateTransform(w.Left - v.Left, w.Top - v.Top);
                        g.FillPath(brush, round);
                    }
                }
                popAt = new Point(v.Left, v.Top);
                popSurface = new Surface(fw, fh);
                popLayer = new NativeWindow();
                popLayer.CreateHandle(new CreateParams
                {
                    Style = unchecked((int)0x80000000), // WS_POPUP
                    ExStyle = 0x80000 | 0x20 | 0x80 | 0x08000000 | 0x8, // layered, click-through, tool window, no activate, topmost
                    X = popAt.X, Y = popAt.Y, Width = fw, Height = fh
                });
                return true;
            }
            catch (Exception ex) { Program.Log(ex); DropPop(); return false; }
        }

        void DrawPop(double shown) // 0 = gone, 1 = the window as it is
        {
            double k = 0.92 + 0.08 * shown;
            float cw = (float)(popShot.Width * k), ch = (float)(popShot.Height * k);
            using (Graphics g = popSurface.Begin())
            {
                g.InterpolationMode = InterpolationMode.Bilinear; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(popShot, (popShot.Width - cw) / 2, (popShot.Height - ch) / 2, cw, ch);
            }
            popSurface.Present(popLayer.Handle, popAt.X, popAt.Y, (byte)Math.Round(255 * RestOpacity * Math.Max(0, Math.Min(1, shown))));
        }

        void DropPop()
        {
            if (popLayer != null) { popLayer.DestroyHandle(); popLayer = null; }
            if (popSurface != null) { popSurface.Dispose(); popSurface = null; }
            if (popShot != null) { popShot.Dispose(); popShot = null; }
        }

        void StartAnim(bool open)
        {
            animOpen = open;
            if (anim != null) anim.Stop();
            DropPop();
            if (Motion.Scale <= 0) { fade = open ? 1 : 0; ApplyGlass(); if (!open) { closeNow = true; Close(); } return; }
            if (MakePop())
            {
                DrawPop(open ? 0 : 1);
                ShowWindow(popLayer.Handle, 8); // SW_SHOWNA
                if (!open) { DwmFlush(); fade = 0; ApplyGlass(); } // the picture is up: the window underneath goes
            }
            if (anim == null) { anim = new System.Windows.Forms.Timer { Interval = 8 }; anim.Tick += (s, a) => AnimStep(); }
            Program.Log("TMPOP " + open + " shot=" + (popShot != null) + " scale=" + Motion.Scale + " layer=" + (popLayer == null ? "" : popLayer.Handle + " " + popShot.Size + " " + popShot.GetPixel(popShot.Width / 2, popShot.Height / 2).A));
            animSw.Reset(); anim.Start(); // the clock starts on the first tick, after the work of showing the window
        }

        void AnimStep()
        {
            if (!animSw.IsRunning) animSw.Start();
            double dur = (animOpen ? 0.22 : 0.16) * Motion.Scale, t = Math.Min(1, animSw.Elapsed.TotalSeconds / dur);
            double shown = animOpen ? Tokens.EaseOut(t) : 1 - Tokens.EaseIn(t);
            Program.Log("TMPOP step " + t.ToString("0.00"));
            if (popShot != null) DrawPop(shown);
            else { fade = shown; ApplyGlass(); } // no picture: a plain fade
            if (t < 1) return;
            anim.Stop();
            if (animOpen) { fade = 1; ApplyGlass(); DwmFlush(); DropPop(); }
            else { DropPop(); closeNow = true; Close(); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!closeNow && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None) && Visible && WindowState != FormWindowState.Minimized)
            {
                e.Cancel = true;
                if (!closing) { closing = true; tick.Stop(); StartAnim(false); }
                return;
            }
            base.OnFormClosing(e);
        }

        // ---------- right-click menu and process info ----------
        sealed class MenuRender : ToolStripProfessionalRenderer
        {
            public MenuRender() : base(new ProfessionalColorTable()) { RoundedEdges = false; }
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                using (var b = new SolidBrush(Theme.Light ? Color.FromArgb(246, 246, 248) : Color.FromArgb(44, 44, 48))) e.Graphics.FillRectangle(b, e.AffectedBounds);
            }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                using (var p = new Pen(Theme.Light ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(50, 255, 255, 255))) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            }
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected || !e.Item.Enabled) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var gp = Round(new RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2), 6)) using (var b = new SolidBrush(Accent)) e.Graphics.FillPath(b, gp);
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = !e.Item.Enabled ? (Theme.Light ? Color.FromArgb(150, 150, 154) : Color.FromArgb(120, 120, 126)) : e.Item.Selected ? Color.White : (Theme.Light ? Color.FromArgb(28, 28, 30) : Color.FromArgb(240, 240, 242));
                base.OnRenderItemText(e);
            }
            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                using (var p = new Pen(Theme.Light ? Color.FromArgb(30, 0, 0, 0) : Color.FromArgb(40, 255, 255, 255))) e.Graphics.DrawLine(p, 10, e.Item.Height / 2, e.Item.Width - 10, e.Item.Height / 2);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && sbDrag) { sbDrag = false; Capture = false; SbPoke(); Invalidate(SbZone()); return; }
            if (e.Button != MouseButtons.Right || sheetText != null || tab == 3 || !tableR.Contains(e.Location)) return;
            int i = (int)((e.Y - tableR.Y + scroll) / RowH);
            if (i < 0 || i >= view.Count) return;
            selPid = view[i].Pid; Invalidate();
            ShowMenu(view[i], PointToScreen(e.Location));
        }

        void ShowMenu(TmRow r, Point at)
        {
            string why = Why(r);
            var m = new ContextMenuStrip { ShowImageMargin = false, Font = Typography.Secondary(), Renderer = new MenuRender(), Padding = new Padding(0, 4, 0, 4) };
            m.BackColor = Theme.Light ? Color.FromArgb(246, 246, 248) : Color.FromArgb(44, 44, 48);
            Action<string, bool, Action> add = (text, on, act) =>
            {
                var it = new ToolStripMenuItem(text) { Enabled = on, Padding = new Padding(8, 4, 8, 4) };
                it.Click += (s, a) => act();
                m.Items.Add(it);
            };
            add("Get Info", true, () => ShowInfo(r));
            m.Items.Add(new ToolStripSeparator());
            add("Quit…", why == null, AskQuit);
            add("Force Quit…", why == null, AskQuit);
            m.Items.Add(new ToolStripSeparator());
            add("Show in Explorer", !string.IsNullOrEmpty(r.Path), () => { try { Process.Start("explorer.exe", "/select,\"" + r.Path + "\""); } catch { } });
            add("Copy Name", true, () => { try { Clipboard.SetText(r.Name); } catch { } });
            add("Copy PID", true, () => { try { Clipboard.SetText(r.Pid.ToString()); } catch { } });
            add("Copy Path", !string.IsNullOrEmpty(r.Path), () => { try { Clipboard.SetText(r.Path); } catch { } });
            m.Closed += (s, a) => BeginInvoke((Action)(() => m.Dispose()));
            m.Show(at);
        }

        List<string[]> infoRows;

        void ShowInfo(TmRow r)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var rows = new List<string[]>();
            rows.Add(new[] { "PID", r.Pid.ToString() });
            rows.Add(new[] { "Path", string.IsNullOrEmpty(r.Path) ? "—" : r.Path });
            rows.Add(new[] { "% CPU", r.Cpu.ToString("0.0", inv) });
            rows.Add(new[] { "Threads", r.Threads.ToString() });
            rows.Add(new[] { "Memory", Bytes(r.Mem) });
            rows.Add(new[] { "Private Memory", Bytes(r.Priv) });
            rows.Add(new[] { "Disk Read / Written", Bytes(r.ReadTot) + " / " + Bytes(r.WriteTot) });
            rows.Add(new[] { "GPU", tab == 4 ? (r.Gpu.ToString("0.0", inv) + "% on " + (r.GpuName.Length > 0 ? r.GpuName : "no GPU") + (r.GpuMem > 0 ? ", " + Bytes(r.GpuMem) : "")) : "Open the GPU tab to measure" });
            Sheet(r.Name, r.Name, r.Pid, true);
            infoRows = rows;
            Invalidate();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            tick.Stop(); glide.Stop(); sbTimer.Stop();
            handleCache = IntPtr.Zero;
            if (anim != null) anim.Stop(); DropPop();
            if (tableBmp != null) { tableBmp.Dispose(); tableBmp = null; }
            try { LiveBlur.Set(this); } catch { }
            if (inst == this) inst = null;
            base.OnFormClosed(e);
        }

        // ---------- genie: minimize, restore and maximize go through MacDock's effect, like Settings ----------
        bool zooming, settling;

        internal void ZoomDone()
        {
            zooming = false; settling = true; ApplyGlass();
            var t = new System.Windows.Forms.Timer { Interval = 150 };
            t.Tick += (s, a) => { t.Dispose(); settling = false; ApplyGlass(); };
            t.Start();
        }

        // ---------- sampling ----------
        void Poll()
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(o =>
            {
                ProcResult r = null;
                try { r = sampler.Sample(); } catch { }
                Interlocked.Exchange(ref busy, 0);
                if (r == null || IsDisposed || !IsHandleCreated) return;
                try { BeginInvoke((Action)(() => Apply(r))); } catch { }
            });
            if (++slow >= 2) { slow = 0; if (Theme.Light != lastLight) { lastLight = Theme.Light; Skin(); } ApplyGlass(); }
        }

        static void Push(List<float> h, double v) { h.Add((float)v); if (h.Count > 90) h.RemoveAt(0); }

        void Apply(ProcResult r)
        {
            if (IsDisposed) return;
            int gpus = last.Gpus.Count;
            last = r;
            if (tab == 4 && r.Gpus.Count != gpus) LayoutAll();
            Push(hGpu, r.GpuTotal); Push(hCpu, r.SysCpu); Push(hRam, r.MemLoad); Push(hRd, r.TotRd); Push(hWr, r.TotWr); Push(hDn, r.NetDn); Push(hUp, r.NetUp);
            Rebuild();
            Invalidate();
        }

        void Rebuild()
        {
            List<TmRow> src = tab == 3 ? last.Nets : last.Procs;
            string q = (search.Text ?? "").Trim();
            var list = new List<TmRow>(src.Count);
            foreach (TmRow r in src)
                if (q.Length == 0 || r.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || r.Pid.ToString() == q) list.Add(r);
            Col c = tabCols[tab][Math.Min(sortCol[tab], tabCols[tab].Length - 1)];
            bool desc = sortDesc[tab];
            if (c.Key == null) list.Sort((a, b) => (desc ? -1 : 1) * string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            else list.Sort((a, b) => { int d = c.Key(a).CompareTo(c.Key(b)); if (d == 0) d = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); return desc ? -d : d; });
            view = list;
            ClampScroll();
        }

        void ClampScroll()
        {
            float max = Math.Max(0, view.Count * RowH - tableR.Height);
            if (scrollTarget > max) scrollTarget = max; if (scrollTarget < 0) scrollTarget = 0;
            if (scroll > max) scroll = max; if (scroll < 0) scroll = 0;
        }

        // ---------- glass ----------
        static double RestOpacity { get { return !LiveBlur.On ? 1 : Theme.Light ? 0.90 : 0.86; } }

        void ApplyGlass()
        {
            if (!IsHandleCreated || IsDisposed || !Visible) return;
            double o = (zooming || settling ? 1 : RestOpacity) * fade;
            if (Math.Abs(Opacity - o) > 0.002) Opacity = o;
            if (!LiveBlur.On || zooming || fade < 0.12) { LiveBlur.Set(this); return; } // the blur joins once the window is faintly visible, so it never pops in ahead of the fade
            GRect w, f;
            if (!GetWindowRect(Handle, out w)) return;
            if (DwmGetWindowAttribute(Handle, 9, out f, 16) != 0) f = w; // the visible frame, without the resize borders
            float radius = WindowState == FormWindowState.Maximized ? 0 : 8f * S;
            LiveBlur.Set(this, new GlassShape(new RectangleF(f.Left - w.Left, f.Top - w.Top, f.Right - f.Left, f.Bottom - f.Top), radius));
            LiveBlur.Presented(Handle, (byte)Math.Round(255 * fade));
        }

        void Skin()
        {
            BackColor = Theme.Light ? Color.FromArgb(246, 246, 248) : Color.FromArgb(30, 30, 32);
            search.BackColor = Theme.Light ? Color.FromArgb(232, 232, 236) : Color.FromArgb(56, 56, 60);
            search.ForeColor = Theme.Light ? Color.FromArgb(30, 30, 32) : Color.FromArgb(240, 240, 242);
        }

        void LayoutAll()
        {
            int w = ClientSize.Width, h = ClientSize.Height, th = ToolH;
            for (int i = 0; i < 3; i++) lightsR[i] = new Rectangle(-1000, -1000, 0, 0); // the native title bar owns these now
            quitR = new Rectangle(P(14), P(14), P(30), P(28));
            int sw = Math.Min(P(196), Math.Max(P(130), w / 4));
            searchR = new Rectangle(w - sw - P(14), P(14), sw, P(28));
            int tw = 0; Font tf = Typography.Secondary();
            for (int i = 0; i < Tabs; i++) { tabW[i] = TextW(tabNames[i], tf) + P(20); tw += tabW[i]; } // each pill fits its own text
            tabsR = new Rectangle(Math.Max(quitR.Right + P(14), Math.Min((w - tw) / 2, searchR.X - P(14) - tw)), P(14), tw, P(28));
            headerR = new Rectangle(0, th, w, HdrH);
            tableR = new Rectangle(0, th + HdrH, w, Math.Max(0, h - th - HdrH - BottomH));
            statsR = new Rectangle(0, tableR.Bottom, tab == 4 ? Math.Min(P(560), w * 2 / 3) : Math.Min(P(340), w * 2 / 5), BottomH);
            graphR = new Rectangle(statsR.Right, tableR.Bottom, w - statsR.Right, BottomH);
            search.Font = Typography.Secondary();
            search.SetBounds(searchR.X + P(28), searchR.Y + (searchR.Height - search.Height) / 2, Math.Max(10, searchR.Width - P(40)), search.Height);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            LayoutAll(); ClampScroll(); ApplyGlass(); Invalidate(); Update(); // repaint in the same frame: no blank strips while resizing
        }

        // ---------- protection ----------
        static readonly string[] protectedNames = { "system", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost", "dwm", "fontdrvhost", "memory compression", "secure system", "macdock" };

        // null when the process may be quit; otherwise why not. MacDock itself and system processes are never ended.
        static string Why(TmRow r)
        {
            if (r == null) return "Select a process first.";
            if (r.Pid < 0) return "This is not a process.";
            if (r.Pid <= 4 || r.Session == 0 || r.Pid == Process.GetCurrentProcess().Id) return "“" + r.Name + "” is a system process and can't be quit.";
            foreach (string n in protectedNames) if (string.Equals(r.Name, n, StringComparison.OrdinalIgnoreCase)) return "“" + r.Name + "” is needed by Windows or MacDock and can't be quit.";
            return null;
        }

        TmRow Selected()
        {
            foreach (TmRow r in view) if (r.Pid == selPid) return r;
            return null;
        }

        void AskQuit()
        {
            TmRow r = Selected();
            string why = Why(r);
            if (why != null) { Sheet(why, null, 0, true); return; }
            Sheet("Are you sure you want to quit this process?\n“" + r.Name + "” (PID " + r.Pid + ")", r.Name, r.Pid, false);
        }

        void Sheet(string text, string name, int pid, bool info)
        {
            sheetText = text; sheetName = name; sheetPid = pid; sheetInfo = info; infoRows = null; Invalidate();
        }

        void DoQuit(bool force)
        {
            int pid = sheetPid; string nm = sheetName;
            TmRow r = null; foreach (TmRow x in view) if (x.Pid == pid) r = x;
            string why = Why(r);
            if (why != null) { Sheet(why, null, 0, true); return; }
            string msg = null;
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    if (force) p.Kill();
                    else if (!p.CloseMainWindow()) msg = "“" + nm + "” has no window to close. Use Force Quit to end it.";
                }
            }
            catch (ArgumentException) { }
            catch (Win32Exception) { msg = "Windows didn't allow ending “" + nm + "”."; }
            catch (InvalidOperationException) { }
            catch (Exception ex) { msg = ex.Message; }
            if (msg != null) Sheet(msg, null, 0, true); else { sheetText = null; Invalidate(); Poll(); }
        }

        // ---------- input ----------
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sbDrag)
            {
                float track = tableR.Height - P(6), th = SbThumb().Height, max = Math.Max(1f, view.Count * RowH - tableR.Height);
                float f = (e.Y - tableR.Y - P(3) - sbGrab) / Math.Max(1f, track - th);
                scrollTarget = scroll = Math.Max(0f, Math.Min(1f, f)) * max;
                SbPoke(); Invalidate(tableR); return;
            }
            bool inZone = sheetText == null && SbNeeded && SbZone().Contains(e.Location);
            if (inZone != sbHover) { sbHover = inZone; SbPoke(); }
            string h = Hit(e.Location); int hr = -1;
            if (sheetText == null && tableR.Contains(e.Location)) { hr = (int)((e.Y - tableR.Y + scroll) / RowH); if (hr >= view.Count) hr = -1; }
            if (h != hot || hr != hotRow) { hot = h; hotRow = hr; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (sbHover && !sbDrag) { sbHover = false; SbPoke(); } if (hot != "" || hotRow != -1) { hot = ""; hotRow = -1; Invalidate(); } }

        string Hit(Point p)
        {
            if (sheetText != null)
            {
                if (sheetOk.Contains(p)) return "sok"; if (sheetCancel.Contains(p)) return "scancel";
                if (sheetQuit.Contains(p)) return "squit"; if (sheetForce.Contains(p)) return "sforce"; return "sheet";
            }
            for (int i = 0; i < 3; i++) if (lightsR[i].Contains(p)) return "light" + i;
            if (quitR.Contains(p)) return "quit";
            if (tabsR.Contains(p)) { int tx = tabsR.X; for (int i = 0; i < Tabs; i++) { tx += tabW[i]; if (p.X < tx || i == Tabs - 1) return "tab" + i; } }
            if (headerR.Contains(p)) { int c = ColAt(p.X); return c < 0 ? "" : "hdr" + c; }
            return "";
        }

        int ColAt(int x)
        {
            Col[] cols = tabCols[tab]; int right = headerR.Right;
            for (int i = cols.Length - 1; i >= 1; i--) { int left = right - P(cols[i].W); if (x >= left) return i; right = left; }
            return 0;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (sheetText == null && SbNeeded && SbZone().Contains(e.Location))
            {
                RectangleF t = SbThumb();
                if (e.Y >= t.Y && e.Y <= t.Bottom) { sbDrag = true; sbGrab = e.Y - t.Y; Capture = true; }
                else { scrollTarget += (e.Y < t.Y ? -1 : 1) * tableR.Height * 0.9f; ClampScroll(); if (!glide.Enabled) glide.Start(); }
                SbPoke(); return;
            }
            string h = Hit(e.Location);
            if (sheetText != null)
            {
                if (h == "sok" || h == "scancel") { sheetText = null; Invalidate(); }
                else if (h == "squit") DoQuit(false);
                else if (h == "sforce") DoQuit(true);
                return;
            }
            if (h == "light2") { Close(); return; }
            if (h == "light0") { WindowState = FormWindowState.Minimized; return; }
            if (h == "light1") { ToggleZoom(); return; }
            if (h == "quit") { AskQuit(); return; }
            if (h.StartsWith("tab")) { PickTab(h[3] - '0'); return; }
            if (h.StartsWith("hdr"))
            {
                int c = int.Parse(h.Substring(3));
                if (sortCol[tab] == c) sortDesc[tab] = !sortDesc[tab]; else { sortCol[tab] = c; sortDesc[tab] = c != 0; }
                Rebuild(); Invalidate(); return;
            }
            if (tableR.Contains(e.Location))
            {
                int i = (int)((e.Y - tableR.Y + scroll) / RowH);
                selPid = i >= 0 && i < view.Count ? view[i].Pid : int.MinValue;
                Focus(); Invalidate();
            }
        }

        void ToggleZoom()
        {
            if (WindowState == FormWindowState.Maximized) { WindowState = FormWindowState.Normal; return; }
            Screen sc = Screen.FromControl(this); Rectangle wa = sc.WorkingArea;
            MaximizedBounds = new Rectangle(wa.X - sc.Bounds.X, wa.Y - sc.Bounds.Y, wa.Width, wa.Height);
            WindowState = FormWindowState.Maximized;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            scrollTarget -= e.Delta / 120f * RowH * 3; ClampScroll();
            SbPoke();
            if (!glide.Enabled) glide.Start();
        }

        void Glide()
        {
            float d = scrollTarget - scroll;
            if (Math.Abs(d) < 0.5f) { scroll = scrollTarget; glide.Stop(); }
            else scroll += d * 0.32f;
            Invalidate(tableR);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { if (sheetText != null) { sheetText = null; Invalidate(); } else if (search.Focused && search.Text.Length > 0) search.Text = ""; else Close(); return true; }
            if (keyData == (Keys.Control | Keys.F)) { search.Focus(); return true; }
            if (keyData == Keys.Delete && !search.Focused && sheetText == null) { AskQuit(); return true; }
            if ((keyData == Keys.Down || keyData == Keys.Up) && !search.Focused && view.Count > 0)
            {
                int i = view.FindIndex(r => r.Pid == selPid) + (keyData == Keys.Down ? 1 : -1);
                i = Math.Max(0, Math.Min(view.Count - 1, i)); selPid = view[i].Pid;
                float top = i * RowH; if (top < scrollTarget) scrollTarget = top; else if (top + RowH > scrollTarget + tableR.Height) scrollTarget = top + RowH - tableR.Height;
                ClampScroll(); if (!glide.Enabled) glide.Start(); Invalidate(); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // Where the visible window will be after maximizing or restoring, so Activity Monitor's zoom can start at once.
        Rectangle ZoomTarget(bool grow)
        {
            if (grow) return Screen.FromControl(this).WorkingArea;
            Rectangle r = RestoreBounds; int b = P(6);
            return new Rectangle(r.X + b, r.Y, r.Width - 2 * b, r.Height - b);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0112) // WM_SYSCOMMAND: minimize, restore and maximize play the genie like the Settings window
            {
                int what = (int)(m.WParam.ToInt64() & 0xFFF0);
                bool grow = what == 0xF030 && WindowState == FormWindowState.Normal, shrink = what == 0xF120 && WindowState == FormWindowState.Maximized;
                if ((grow || shrink) && Genie.Zoom(Handle, () => { zooming = true; ApplyGlass(); WindowState = grow ? FormWindowState.Maximized : FormWindowState.Normal; Refresh(); }, ZoomTarget(grow))) return;
                IntPtr own = Handle;
                if (what == 0xF020 && WindowState != FormWindowState.Minimized && Genie.TryMinimize(own, () => NativeMethods.ShowWindowAsync(own, 6))) return;
                if (what == 0xF120 && WindowState == FormWindowState.Minimized && Genie.TryRestore(own, () => NativeMethods.ShowWindowAsync(own, 9))) return;
            }
            if (m.Msg != 0) { base.WndProc(ref m); return; } // native title bar and frame: Windows handles everything
            // (the custom caption handling below is no longer used)
            if (m.Msg == 0xA0 || m.Msg == 0x2A2) // WM_NCMOUSEMOVE, WM_NCMOUSELEAVE
            {
                string nh = "";
                if (m.Msg == 0xA0)
                {
                    int ht = (int)m.WParam;
                    if (ht == 8) nh = "light0"; else if (ht == 9) nh = "light1"; else if (ht == 20) nh = "light2";
                    var tme = new TRACKMOUSE { cb = 16, flags = 0x12, hwnd = Handle }; TrackMouseEvent(ref tme); // leave, non-client
                }
                if (nh != hot) { hot = nh; Invalidate(new Rectangle(lightsR[0].X, 0, lightsR[2].Right - lightsR[0].X, lightsR[0].Height)); }
                if (m.Msg == 0x2A2) { pressedCap = -1; }
                base.WndProc(ref m); return;
            }
            if (m.Msg == 0xA1 && ((int)m.WParam == 8 || (int)m.WParam == 9 || (int)m.WParam == 20)) { pressedCap = (int)m.WParam; return; } // WM_NCLBUTTONDOWN
            if (m.Msg == 0xA2 && ((int)m.WParam == 8 || (int)m.WParam == 9 || (int)m.WParam == 20)) // WM_NCLBUTTONUP
            {
                int ht = (int)m.WParam; bool same = pressedCap == ht; pressedCap = -1;
                if (same) { if (ht == 20) Close(); else if (ht == 8) WindowState = FormWindowState.Minimized; else ToggleZoom(); }
                return;
            }
            if (m.Msg == 0x84) // WM_NCHITTEST: drag by the toolbar, resize by the edges
            {
                long l = m.LParam.ToInt64();
                Point p = PointToClient(new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)));
                int b = P(6), w = ClientSize.Width, h = ClientSize.Height;
                for (int ci = 0; ci < 3; ci++) if (lightsR[ci].Contains(p)) { m.Result = (IntPtr)(ci == 0 ? 8 : ci == 1 ? 9 : 20); return; } // HTMINBUTTON, HTMAXBUTTON (snap layouts), HTCLOSE
                if (WindowState != FormWindowState.Maximized && sheetText == null)
                {
                    bool L = p.X < b, R = p.X >= w - b, T = p.Y < b, B = p.Y >= h - b;
                    if (T && L) { m.Result = (IntPtr)13; return; } if (T && R) { m.Result = (IntPtr)14; return; }
                    if (B && L) { m.Result = (IntPtr)16; return; } if (B && R) { m.Result = (IntPtr)17; return; }
                    if (L) { m.Result = (IntPtr)10; return; } if (R) { m.Result = (IntPtr)11; return; }
                    if (T) { m.Result = (IntPtr)12; return; } if (B) { m.Result = (IntPtr)15; return; }
                }
                if (sheetText == null && p.Y < ToolH && Hit(p) == "" && !searchR.Contains(p)) { m.Result = (IntPtr)2; return; }
                m.Result = (IntPtr)1; return;
            }
            base.WndProc(ref m);
        }

        // ---------- painting ----------
        static Color Txt(float a) { return Color.FromArgb((int)(255 * a), Theme.Light ? 28 : 255, Theme.Light ? 28 : 255, Theme.Light ? 30 : 255); }
        static Color Fill(int lightA, int darkA) { return Theme.Light ? Color.FromArgb(lightA, 0, 0, 0) : Color.FromArgb(darkA, 255, 255, 255); }
        static readonly Color Accent = Color.FromArgb(10, 132, 255);

        static GraphicsPath Round(RectangleF r, float rad)
        {
            var gp = new GraphicsPath(); float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            gp.AddArc(r.X, r.Y, d, d, 180, 90); gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90); gp.CloseFigure();
            return gp;
        }

        static void FillRound(Graphics g, Color c, RectangleF r, float rad) { using (var gp = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, gp); }

        static readonly StringFormat sfLeft = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
        static readonly StringFormat sfRight = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        static readonly StringFormat sfCenter = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        // GDI text (TextRenderer): measures and draws alike, so nothing is clipped. GDI has no alpha, so the colour is blended onto the window colour.
        void Draw(Graphics g, string s, Font f, Color c, RectangleF r, StringFormat sf)
        {
            Color bg = BackColor; int a = c.A;
            Color solid = Color.FromArgb(255, (c.R * a + bg.R * (255 - a)) / 255, (c.G * a + bg.G * (255 - a)) / 255, (c.B * a + bg.B * (255 - a)) / 255);
            TextFormatFlags fl = TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | (s.IndexOf('\\') > 2 ? TextFormatFlags.PathEllipsis : TextFormatFlags.EndEllipsis) | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            if (sf.Alignment == StringAlignment.Far) fl |= TextFormatFlags.Right;
            else if (sf.Alignment == StringAlignment.Center) fl |= TextFormatFlags.HorizontalCenter;
            if (sf.LineAlignment == StringAlignment.Near) { fl &= ~(TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter); fl |= TextFormatFlags.WordBreak | TextFormatFlags.Top | TextFormatFlags.HorizontalCenter; }
            TextRenderer.DrawText(g, s, f, Rectangle.Round(r), solid, fl);
        }

        static int TextW(string s, Font f) { return TextRenderer.MeasureText(s, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(BackColor);
            DrawToolbar(g);
            DrawTable(g);
            DrawBottom(g);
            if (GlassRim.On) GlassRim.Draw(g, new RectangleF(0.5f, 0.5f, ClientSize.Width - 1, ClientSize.Height - 1), WindowState == FormWindowState.Maximized ? 1 : 8 * S, S, false, null, GlassRim.Soft);
            if (sheetText != null) DrawSheet(g);
        }

        void DrawToolbar(Graphics g)
        {
            // Windows caption buttons: minimize, maximize / restore, close (red on hover), thin Fluent-style glyphs
            bool zoomed = WindowState == FormWindowState.Maximized;
            for (int i = 0; i < 3; i++)
            {
                Rectangle r = lightsR[i];
                bool over = hot == "light" + i;
                Color ink = Txt(ContainsFocus || Form.ActiveForm == this ? 0.95f : 0.5f);
                if (over) { using (var b = new SolidBrush(i == 2 ? Color.FromArgb(196, 43, 28) : Fill(14, 22))) g.FillRectangle(b, r); if (i == 2) ink = Color.White; }
                using (var pen = new Pen(ink, Math.Max(1f, S)) { LineJoin = LineJoin.Miter })
                {
                    g.SmoothingMode = SmoothingMode.None;
                    float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, k = 5 * S;
                    int x0 = (int)Math.Round(cx - k / 2), y0 = (int)Math.Round(cy - k / 2), n = (int)Math.Round(k);
                    if (i == 0) g.DrawLine(pen, x0, (int)cy, x0 + n, (int)cy);
                    else if (i == 1)
                    {
                        if (!zoomed) g.DrawRectangle(pen, x0, y0, n, n);
                        else
                        {
                            int o = Math.Max(2, (int)(2 * S));
                            g.DrawRectangle(pen, x0, y0 + o, n - o, n - o);
                            g.DrawLines(pen, new[] { new Point(x0 + o, y0 + o), new Point(x0 + o, y0), new Point(x0 + n, y0), new Point(x0 + n, y0 + n - o), new Point(x0 + n - o, y0 + n - o) });
                        }
                    }
                    else { g.SmoothingMode = SmoothingMode.AntiAlias; g.DrawLine(pen, x0, y0, x0 + n, y0 + n); g.DrawLine(pen, x0, y0 + n, x0 + n, y0); }
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                }
            }
            // quit button: xmark in a circle (SF "xmark.circle" style), dim when nothing is selected
            bool can = Selected() != null;
            if (hot == "quit") FillRound(g, Fill(18, 28), quitR, P(8));
            float a = can ? 0.9f : 0.35f;
            using (var pen = new Pen(Txt(a), 1.5f * S) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                float cx = quitR.X + quitR.Width / 2f, cy = quitR.Y + quitR.Height / 2f, rr = 8 * S, k = 3 * S;
                g.DrawEllipse(pen, cx - rr, cy - rr, rr * 2, rr * 2);
                g.DrawLine(pen, cx - k, cy - k, cx + k, cy + k); g.DrawLine(pen, cx - k, cy + k, cx + k, cy - k);
            }
            // segmented tabs
            FillRound(g, Fill(10, 18), tabsR, tabsR.Height / 2f);
            float segX = tabsR.X;
            for (int i = 0; i < Tabs; i++)
            {
                var seg = new RectangleF(segX + 2 * S, tabsR.Y + 2 * S, tabW[i] - 4 * S, tabsR.Height - 4 * S);
                segX += tabW[i];
                if (i == tab) FillRound(g, Theme.Light ? Color.FromArgb(235, 255, 255, 255) : Color.FromArgb(90, 255, 255, 255), seg, seg.Height / 2f);
                else if (hot == "tab" + i) FillRound(g, Fill(12, 16), seg, seg.Height / 2f);
                Draw(g, tabNames[i], Typography.Secondary(), Txt(i == tab ? 1f : 0.7f), seg, sfCenter);
            }
            // search pill with a magnifier
            FillRound(g, search.BackColor, searchR, searchR.Height / 2f);
            using (var pen = new Pen(Txt(0.5f), 1.4f * S) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                float cx = searchR.X + 14 * S, cy = searchR.Y + searchR.Height / 2f - 1 * S, rr = 4.5f * S;
                g.DrawEllipse(pen, cx - rr, cy - rr, rr * 2, rr * 2);
                g.DrawLine(pen, cx + rr * 0.72f, cy + rr * 0.72f, cx + rr * 1.6f, cy + rr * 1.6f);
            }
            if (search.Text.Length == 0 && !search.Focused) Draw(g, "Search", Typography.Secondary(), Txt(0.4f), new RectangleF(search.Left, search.Top, search.Width, search.Height), sfLeft);
            using (var pen = new Pen(Fill(22, 22), 1)) g.DrawLine(pen, 0, ToolH - 1, ClientSize.Width, ToolH - 1);
        }

        void DrawTable(Graphics g)
        {
            Col[] cols = tabCols[tab];
            // header
            int right = headerR.Right; var edges = new int[cols.Length];
            for (int i = cols.Length - 1; i >= 1; i--) { edges[i] = right - P(cols[i].W); right = edges[i]; }
            edges[0] = 0;
            Font hf = Typography.Label();
            for (int i = 0; i < cols.Length; i++)
            {
                int x0 = edges[i], x1 = i == cols.Length - 1 ? headerR.Right : edges[i + 1];
                var cell = new RectangleF(x0 + P(i == 0 ? 36 : 6), headerR.Y, x1 - x0 - P(i == 0 ? 36 : 18), headerR.Height);
                bool sorted = sortCol[tab] == i;
                string title = cols[i].Title;
                Draw(g, title, hf, Txt(sorted ? 0.95f : 0.6f), cell, i == 0 ? sfLeft : sfRight);
                if (sorted)
                {
                    float ax = i == 0 ? cell.X + TextW(title, hf) + 8 * S : cell.Right - TextW(title, hf) - 8 * S, ay = headerR.Y + headerR.Height / 2f, k = 3 * S;
                    using (var pen = new Pen(Txt(0.8f), 1.3f * S) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        float d = sortDesc[tab] ? 1 : -1;
                        g.DrawLines(pen, new[] { new PointF(ax - k, ay - d * k / 2), new PointF(ax, ay + d * k / 2), new PointF(ax + k, ay - d * k / 2) });
                    }
                }
                if (i > 0) using (var pen = new Pen(Fill(14, 14), 1)) g.DrawLine(pen, x0, headerR.Y + P(5), x0, headerR.Bottom - P(5));
            }
            using (var pen = new Pen(Fill(22, 22), 1)) g.DrawLine(pen, 0, headerR.Bottom - 1, headerR.Right, headerR.Bottom - 1);

            // rows
            if (tableR.Height <= 0) return;
            // The rows are drawn into a buffer the size of the table and copied over, so nothing can spill onto the header or footer.
            Graphics real = g; Bitmap tb = TableBuffer();
            g = Graphics.FromImage(tb);
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(BackColor);
            g.TranslateTransform(-tableR.X, -tableR.Y);
            Font bf = Typography.Body(); int loaded = 0; bool more = false;
            int first = Math.Max(0, (int)(scroll / RowH)), lastRow = Math.Min(view.Count - 1, (int)((scroll + tableR.Height) / RowH));
            for (int i = first; i <= lastRow; i++)
            {
                TmRow r = view[i];
                float y = tableR.Y + i * RowH - scroll;
                var row = new RectangleF(P(8), y + P(1), tableR.Width - P(16), RowH - P(2));
                bool sel = r.Pid == selPid, active = ContainsFocus || Form.ActiveForm == this;
                if (sel) FillRound(g, active ? Accent : Fill(30, 40), row, P(7));
                else if (i == hotRow) FillRound(g, Fill(10, 14), row, P(7));
                else if (i % 2 == 1) FillRound(g, Fill(5, 6), row, P(7));
                Color tc = sel && active ? Color.White : Txt(1f), dc = sel && active ? Color.FromArgb(235, 255, 255, 255) : Txt(0.85f);
                // icon + name
                Bitmap ic = tab == 3 ? null : IconFor(r.Path, ref loaded, ref more);
                int isz = P(16);
                if (ic != null) g.DrawImage(ic, new Rectangle(P(18), (int)(y + (RowH - isz) / 2f), isz, isz));
                Draw(g, r.Name, bf, tc, new RectangleF(P(18) + (tab == 3 ? 0 : isz + P(8)), y, edges.Length > 1 ? edges[1] - P(18) - isz - P(14) : 100, RowH), sfLeft);
                for (int c = 1; c < cols.Length; c++)
                {
                    int x1 = c == cols.Length - 1 ? tableR.Right : edges[c + 1];
                    Draw(g, cols[c].Text(r), bf, dc, new RectangleF(edges[c], y, x1 - edges[c] - P(18), RowH), sfRight);
                }
            }
            g.Dispose(); g = real;
            g.DrawImage(tb, new Rectangle(tableR.X, tableR.Y, tb.Width, tb.Height));
            if (more) BeginInvoke((Action)(() => Invalidate(tableR)));
            DrawScrollbar(g);
        }

        Bitmap IconFor(string path, ref int loaded, ref bool more)
        {
            if (string.IsNullOrEmpty(path)) return Generic();
            Bitmap b;
            if (icons.TryGetValue(path, out b)) return b;
            if (loaded >= 4) { more = true; return Generic(); }
            loaded++;
            try
            {
                using (Icon ic = Icon.ExtractAssociatedIcon(path))
                {
                    int sz = P(16);
                    b = new Bitmap(sz, sz);
                    using (var gg = Graphics.FromImage(b)) { gg.InterpolationMode = InterpolationMode.HighQualityBicubic; gg.DrawImage(ic.ToBitmap(), 0, 0, sz, sz); }
                }
            }
            catch { b = Generic(); return b; }
            icons[path] = b;
            return b;
        }

        // Processes whose file can't be read get Windows' plain application icon rather than an empty square.
        Bitmap Generic()
        {
            if (genericIcon == null)
            {
                int sz = P(16); genericIcon = new Bitmap(sz, sz);
                using (var gg = Graphics.FromImage(genericIcon)) { gg.InterpolationMode = InterpolationMode.HighQualityBicubic; using (Bitmap app = SystemIcons.Application.ToBitmap()) gg.DrawImage(app, 0, 0, sz, sz); }
            }
            return genericIcon;
        }

        // ---------- bottom strip: numbers on the left, history graph on the right ----------
        void DrawBottom(Graphics g)
        {
            using (var pen = new Pen(Fill(22, 22), 1)) g.DrawLine(pen, 0, tableR.Bottom, ClientSize.Width, tableR.Bottom);
            string[][] lines;
            ProcResult r = last;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (tab == 0) lines = new[] { new[] { "CPU Load", r.SysCpu.ToString("0.0", inv) + "%" }, new[] { "Processes", r.Procs.Count.ToString() }, new[] { "Threads", r.Threads.ToString() } };
            else if (tab == 1) lines = new[] { new[] { "Physical Memory", Bytes(r.PhysTotal) }, new[] { "Memory Used", Bytes(r.PhysTotal - r.PhysAvail) }, new[] { "Available", Bytes(r.PhysAvail) }, new[] { "Committed", Bytes(r.CommitUsed) } };
            else if (tab == 2) lines = new[] { new[] { "Reads/s", Rate(r.TotRd) }, new[] { "Writes/s", Rate(r.TotWr) } };
            else if (tab == 3) lines = new[] { new[] { "Received/s", Rate(r.NetDn) }, new[] { "Sent/s", Rate(r.NetUp) } };
            else { lines = new string[0][]; DrawGpuDetails(g, r); }
            Font lf = Typography.Secondary(), vf = Typography.Heading();
            float y = statsR.Y + P(14), lh = P(22);
            foreach (string[] ln in lines)
            {
                float lab = P(150);
                if (ln[0].Length == 0) // a full-width line (adapter names, one per line)
                    foreach (string one in ln[1].Split('\n'))
                    {
                        if (one.Length == 0) continue;
                        Draw(g, one, lf, Txt(0.6f), new RectangleF(P(18), y, statsR.Width - P(26), lh), sfLeft);
                        y += lh;
                    }
                else
                {
                    Draw(g, ln[0], lf, Txt(0.6f), new RectangleF(P(18), y, lab - P(6), lh), sfLeft);
                    Draw(g, ln[1], vf, Txt(1f), new RectangleF(P(18) + lab, y, statsR.Width - P(18) - lab - P(8), lh), sfLeft);
                    y += lh;
                }
            }
            var box = new Rectangle(graphR.X + P(8), graphR.Y + P(12), graphR.Width - P(26), graphR.Height - P(24));
            if (box.Width < 20) return;
            FillRound(g, Fill(6, 10), box, P(8));
            GraphicsState st = g.Save();
            using (var clip = Round(box, P(8))) g.SetClip(clip);
            Color blue = Accent, red = Color.FromArgb(255, 69, 58), green = Color.FromArgb(48, 209, 88);
            if (tab == 0) Spark(g, box, hCpu, 100, Load(r.SysCpu, green));
            else if (tab == 1) Spark(g, box, hRam, 100, Load(r.MemLoad, green));
            else if (tab == 2) { Spark(g, box, hRd, 0, blue, hWr); Spark(g, box, hWr, 0, red, hRd); }
            else if (tab == 3) { Spark(g, box, hDn, 0, blue, hUp); Spark(g, box, hUp, 0, red, hDn); }
            else Spark(g, box, hGpu, 100, Load(r.GpuTotal, Color.FromArgb(191, 90, 242)));
            g.Restore(st);
        }

        // GPU tab footer: totals on top, then one card per adapter, side by side
        const int GpuBlockH = 8 + 24 + 6 * 18 + 8 + 8, GpuTotalsH = 40 + 10; // card plus the gap under it
        int GpuCols(int width) { return Math.Max(1, (width - P(26)) / P(205)); }
        // The software render driver is only listed when there is nothing else.
        static List<GpuInfo> ShownGpus(ProcResult r)
        {
            var real = r.Gpus.FindAll(a => a.Kind != "Software");
            return real.Count > 0 ? real : r.Gpus;
        }

        void DrawGpuDetails(Graphics g, ProcResult r)
        {
            Font lf = Typography.Secondary(), vf = Typography.Heading();
            float x = P(12), y = statsR.Y + P(12), w = statsR.Width - P(12);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            long vtotal = 0; foreach (GpuInfo a0 in r.Gpus) vtotal += a0.Vram;
            string[][] totals = {
                new[] { "GPU Load", r.GpuOk ? r.GpuTotal.ToString("0.0", inv) + "%" : "Reading…" },
                new[] { "Total Video Memory", r.GpuOk && vtotal > 0 ? Bytes(vtotal) : "—" },
                new[] { "In Use / Remaining", r.GpuOk ? Bytes(r.GpuMemTotal) + " / " + (vtotal > r.GpuMemTotal ? Bytes(vtotal - r.GpuMemTotal) : "—") : "—" } };
            float tw = w / totals.Length;
            for (int i = 0; i < totals.Length; i++)
            {
                Draw(g, totals[i][0], lf, Txt(0.6f), new RectangleF(x + i * tw + P(10), y, tw - P(12), P(18)), sfLeft);
                Draw(g, totals[i][1], vf, Txt(1f), new RectangleF(x + i * tw + P(10), y + P(20), tw - P(12), P(20)), sfLeft);
            }
            y += P(GpuTotalsH);
            if (!r.GpuOk) return;
            List<GpuInfo> list = ShownGpus(r);
            int cols = GpuCols(statsR.Width);
            float cw = (w + P(8)) / cols, kw = P(96), rh = P(18);
            for (int i = 0; i < list.Count; i++)
            {
                GpuInfo a = list[i];
                float cx = x + (i % cols) * cw, cy = y + (i / cols) * P(GpuBlockH);
                var card = new RectangleF(cx, cy, cw - P(8), P(GpuBlockH - 8));
                if (card.Bottom > statsR.Bottom) break; // whole cards only
                FillRound(g, Fill(6, 10), card, P(8));
                float ix = card.X + P(10), iw = card.Width - P(20);
                cy += P(8);
                // text is blended against the window colour, so it is drawn straight over the faint card fill
                Draw(g, a.Name, vf, Txt(1f), new RectangleF(ix, cy, iw, P(20)), sfLeft);
                cy += P(24);
                string[][] rows = {
                    new[] { "Type", a.Kind },
                    new[] { "Dedicated", a.Vram > 0 ? Bytes(a.Vram) : "None" },
                    new[] { "Shared", a.Shared > 0 ? Bytes(a.Shared) : "None" },
                    new[] { "Load", a.Load.ToString("0.0", inv) + "%" },
                    new[] { "In use", Bytes(a.UsedDedicated) },
                    new[] { "Driver", a.Driver.Length > 0 ? a.Driver : "—" } };
                foreach (string[] row in rows)
                {
                    Draw(g, row[0], lf, Txt(0.6f), new RectangleF(ix, cy, kw, rh), sfLeft);
                    Draw(g, row[1], lf, Txt(1f), new RectangleF(ix + P(60), cy, iw - P(60), rh), sfRight);
                    cy += rh;
                }
            }
        }

        static Color Load(double v, Color ok) { return v > 90 ? Color.FromArgb(255, 69, 58) : v > 70 ? Color.FromArgb(255, 159, 10) : ok; }

        // A line with a soft fill under it. fixedMax 0 = scale to the largest value seen in this and the other series.
        static void Spark(Graphics g, Rectangle box, List<float> h, float fixedMax, Color c, List<float> other = null)
        {
            if (h.Count < 2) return;
            float max = fixedMax;
            if (max <= 0)
            {
                max = 1024;
                foreach (float v in h) if (v > max) max = v;
                if (other != null) foreach (float v in other) if (v > max) max = v;
                max *= 1.15f;
            }
            const int N = 90;
            var pts = new PointF[h.Count];
            for (int i = 0; i < h.Count; i++)
                pts[i] = new PointF(box.Right - (h.Count - 1 - i) * (box.Width / (float)(N - 1)), box.Bottom - 3 - Math.Min(1f, h[i] / max) * (box.Height - 8));
            var fill = new PointF[pts.Length + 2];
            Array.Copy(pts, fill, pts.Length); fill[pts.Length] = new PointF(pts[pts.Length - 1].X, box.Bottom); fill[pts.Length + 1] = new PointF(pts[0].X, box.Bottom);
            using (var b = new LinearGradientBrush(box, Color.FromArgb(110, c), Color.FromArgb(0, c), 90f)) g.FillPolygon(b, fill);
            using (var pen = new Pen(c, 1.8f) { LineJoin = LineJoin.Round }) g.DrawLines(pen, pts);
        }

        // ---------- confirm sheet ----------
        void DrawSheet(Graphics g)
        {
            using (var b = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillRectangle(b, ClientRectangle);
            if (infoRows != null) { DrawInfo(g); return; }
            int w = P(380), h = P(sheetInfo ? 150 : 176);
            var card = new Rectangle((ClientSize.Width - w) / 2, Math.Max(P(60), (ClientSize.Height - h) / 3), w, h);
            FillRound(g, Theme.Light ? Color.FromArgb(250, 250, 250, 252) : Color.FromArgb(255, 48, 48, 52), card, P(14));
            if (GlassRim.On) GlassRim.Draw(g, new RectangleF(card.X + .5f, card.Y + .5f, card.Width - 1, card.Height - 1), 14 * S, S, false, null, GlassRim.Soft);
            string[] parts = sheetText.Split('\n');
            Draw(g, parts[0], Typography.Heading(), Txt(1f), new RectangleF(card.X + P(20), card.Y + P(18), card.Width - P(40), P(44)), new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near });
            if (parts.Length > 1) Draw(g, parts[1], Typography.Secondary(), Txt(0.65f), new RectangleF(card.X + P(20), card.Y + P(62), card.Width - P(40), P(26)), sfCenter);
            int bh = P(30), by = card.Bottom - P(18) - bh;
            sheetOk = sheetCancel = sheetQuit = sheetForce = Rectangle.Empty;
            if (sheetInfo)
            {
                sheetOk = new Rectangle(card.X + (card.Width - P(110)) / 2, by, P(110), bh);
                SheetBtn(g, sheetOk, "OK", true, "sok");
            }
            else
            {
                int bw = (card.Width - P(40) - P(16)) / 3;
                sheetCancel = new Rectangle(card.X + P(20), by, bw, bh);
                sheetForce = new Rectangle(sheetCancel.Right + P(8), by, bw, bh);
                sheetQuit = new Rectangle(sheetForce.Right + P(8), by, bw, bh);
                SheetBtn(g, sheetCancel, "Cancel", false, "scancel");
                SheetBtn(g, sheetForce, "Force Quit", false, "sforce");
                SheetBtn(g, sheetQuit, "Quit", true, "squit");
            }
        }

        // Get Info: a card with the process's details, labels on the left and values on the right
        void DrawInfo(Graphics g)
        {
            int w = Math.Min(P(600), ClientSize.Width - P(24)), rowH = P(24), h = P(76) + infoRows.Count * rowH + P(66);
            var card = new Rectangle((ClientSize.Width - w) / 2, Math.Max(P(16), (ClientSize.Height - h) / 3), w, h);
            FillRound(g, Theme.Light ? Color.FromArgb(250, 250, 250, 252) : Color.FromArgb(255, 48, 48, 52), card, P(14));
            if (GlassRim.On) GlassRim.Draw(g, new RectangleF(card.X + .5f, card.Y + .5f, card.Width - 1, card.Height - 1), 14 * S, S, false, null, GlassRim.Soft);
            TmRow cur = null; foreach (TmRow x in view) if (x.Pid == sheetPid) cur = x;
            int loaded = 0; bool more = false;
            Bitmap pic = cur != null ? IconFor(cur.Path, ref loaded, ref more) : null;
            if (pic != null) g.DrawImage(pic, new Rectangle(card.X + P(20), card.Y + P(20), P(16), P(16)));
            Draw(g, sheetText, Typography.Title(), Txt(1f), new RectangleF(card.X + P(44), card.Y + P(14), card.Width - P(64), P(30)), sfLeft);
            using (var pen = new Pen(Fill(22, 22), 1)) g.DrawLine(pen, card.X + P(16), card.Y + P(52), card.Right - P(16), card.Y + P(52));
            float y = card.Y + P(60); float lw = Math.Min(card.Width * 0.3f, P(170));
            foreach (string[] row in infoRows)
            {
                Draw(g, row[0], Typography.Secondary(), Txt(0.6f), new RectangleF(card.X + P(20), y, lw - P(8), rowH), sfRight);
                Draw(g, row[1], Typography.Secondary(), Txt(1f), new RectangleF(card.X + P(20) + lw + P(8), y, card.Width - lw - P(48), rowH), sfLeft);
                y += rowH;
            }
            sheetOk = new Rectangle(card.X + (card.Width - P(110)) / 2, card.Bottom - P(18) - P(30), P(110), P(30));
            sheetCancel = sheetQuit = sheetForce = Rectangle.Empty;
            SheetBtn(g, sheetOk, "OK", true, "sok");
        }

        void SheetBtn(Graphics g, Rectangle r, string text, bool primary, string id)
        {
            Color bg = primary ? (hot == id ? Color.FromArgb(40, 150, 255) : Accent) : (hot == id ? Fill(26, 40) : Fill(14, 24));
            FillRound(g, bg, r, P(8));
            Draw(g, text, Typography.Secondary(), primary ? Color.White : Txt(1f), r, sfCenter);
        }
    }
}
