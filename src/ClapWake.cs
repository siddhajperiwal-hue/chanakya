using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.Foundation;
using Windows.Media.Control;

[assembly: System.Reflection.AssemblyTitle("Clap Wake")]

static class Native {
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUT { public uint size, time; }
    [DllImport("user32")] static extern bool GetLastInputInfo(ref LASTINPUT i);
    public static int IdleMs() { var i = new LASTINPUT { size = 8 }; return GetLastInputInfo(ref i) ? (int)((uint)Environment.TickCount - i.time) : int.MaxValue; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WAVEINCAPS { public ushort mid, pid; public uint ver; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name; public uint formats; public ushort ch, res; }
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WAVEFORMATEX { public ushort tag, ch; public uint rate, bps; public ushort align, bits, cb; }
    [StructLayout(LayoutKind.Sequential)]
    public struct WAVEHDR { public IntPtr data; public int len, rec; public IntPtr user; public int flags, loops; public IntPtr next, res; }
    [DllImport("winmm")] public static extern int waveInGetNumDevs();
    [DllImport("winmm", CharSet = CharSet.Unicode)] public static extern int waveInGetDevCapsW(IntPtr id, out WAVEINCAPS c, int size);
    [DllImport("winmm")] public static extern int waveInOpen(out IntPtr h, int id, ref WAVEFORMATEX f, IntPtr cb, IntPtr inst, int flags);
    [DllImport("winmm")] public static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm")] public static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm")] public static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm")] public static extern int waveInStart(IntPtr h);
    [DllImport("winmm")] public static extern int waveInReset(IntPtr h);
    [DllImport("winmm")] public static extern int waveInClose(IntPtr h);
    [DllImport("kernel32")] public static extern uint SetThreadExecutionState(uint f);
    [DllImport("user32")] public static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr x);
    [DllImport("user32")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32")] public static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid g, int flags);
}

// Audio stays in a small memory buffer and is discarded.
class Listener {
    public const string MicName = "Karnage";
    public Action<ClapDetector, int> OnClaps; public Action<string> OnStatus, OnMiss; public volatile Voice Speech;
    public double MinLevel = 0.02; public volatile ClapDetector Det; int needed = 2;
    public int Needed { set { needed = value; var d = Det; if (d != null) d.Needed = value; } }
    volatile bool run; Thread th;
    public void Start() { if (run) return; if (th != null) th.Join(); run = true; th = new Thread(Loop); th.IsBackground = true; th.Start(); }
    public void Stop() { run = false; }
    static int FindMic() {
        int c = Native.waveInGetNumDevs();
        for (int i = 0; i < c; i++) {
            Native.WAVEINCAPS w;
            if (Native.waveInGetDevCapsW((IntPtr)i, out w, Marshal.SizeOf(typeof(Native.WAVEINCAPS))) == 0 && w.name.IndexOf(MicName, StringComparison.OrdinalIgnoreCase) >= 0) return i;
        }
        return -1;
    }
    void Loop() {
        while (run) {
            string err = Capture();
            if (!run) break;
            OnStatus(err);
            for (int i = 0; i < 30 && run; i++) Thread.Sleep(100);
        }
    }
    string Capture() {
        int id = FindMic(); if (id < 0) return "Karnage mic not found";
        var f = new Native.WAVEFORMATEX { tag = 1, ch = 1, rate = 16000, bps = 32000, align = 2, bits = 16 };
        using (var ev = new AutoResetEvent(false)) {
            IntPtr h; int r = Native.waveInOpen(out h, id, ref f, ev.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000);
            if (r != 0) return "Could not open mic (error " + r + ")";
            const int N = 4, Bytes = 1600; int hs = Marshal.SizeOf(typeof(Native.WAVEHDR));
            var hdr = new IntPtr[N]; var buf = new IntPtr[N]; var s = new short[Bytes / 2];
            var det = new ClapDetector { MinLevel = MinLevel }; Det = det; det.Needed = needed; det.OnMiss = OnMiss;
            try {
                for (int i = 0; i < N; i++) {
                    buf[i] = Marshal.AllocHGlobal(Bytes); hdr[i] = Marshal.AllocHGlobal(hs);
                    Marshal.StructureToPtr(new Native.WAVEHDR { data = buf[i], len = Bytes }, hdr[i], false);
                    Native.waveInPrepareHeader(h, hdr[i], hs); Native.waveInAddBuffer(h, hdr[i], hs);
                }
                Native.waveInStart(h); OnStatus(null);
                int cur = 0;
                while (run) {
                    if (!ev.WaitOne(2000)) return "Mic stopped sending audio";
                    while (run) {
                        var w = (Native.WAVEHDR)Marshal.PtrToStructure(hdr[cur], typeof(Native.WAVEHDR));
                        if ((w.flags & 1) == 0) break;
                        int c = w.rec / 2; Marshal.Copy(buf[cur], s, 0, c);
                        int hit = det.Feed(s, c); var sp = Speech; if (sp != null) sp.Feed(s, c);
                        if (Native.waveInAddBuffer(h, hdr[cur], hs) != 0) return "Mic disconnected";
                        cur = (cur + 1) % N;
                        if (hit > 0 && run) OnClaps(det, hit);
                    }
                }
                return null;
            } finally {
                Native.waveInReset(h);
                for (int i = 0; i < N; i++) if (hdr[i] != IntPtr.Zero) { Native.waveInUnprepareHeader(h, hdr[i], hs); Marshal.FreeHGlobal(hdr[i]); Marshal.FreeHGlobal(buf[i]); }
                Native.waveInClose(h);
            }
        }
    }
}

class App : Form {
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", Cfg = @"Software\ClapWake";
    static readonly string LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "clapwake.log");
    NotifyIcon tray = new NotifyIcon(); Listener mic = new Listener();
    System.Windows.Forms.Timer testTimer = new System.Windows.Forms.Timer();
    int display = 1; bool testing; int testHits;
    bool locked; EventWaitHandle sleepEv, pingEv, wakeEv;

    static void Log(string s) {
        try {
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 200000) File.Delete(LogPath);
            File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + "\r\n");
        } catch { }
    }
    App(bool sleepNow) {
        ShowInTaskbar = false; FormBorderStyle = FormBorderStyle.FixedToolWindow;
        sleepEv = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\ClapWake.Sleep");
        pingEv = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\ClapWake.ScreenOff");
        mic.MinLevel = Level();
        mic.OnStatus = e => { Log(e ?? "listening"); Ui(() => tray.Text = "Clap Wake" + (e == null ? "" : " - " + e)); };
        mic.OnMiss = x => { var dt = mic.Det; string tr = dt == null ? "" : dt.LastTrace; Ui(() => { Log(x); Log("  " + tr); }); };
        mic.OnClaps = (d, n) => { string lv = d.Levels; bool soft = d.Quietest < d.MinLevel * ClapDetector.SleepFactor || d.Loudest < d.MinLevel * ClapDetector.LoudestFactor;   // going to sleep needs clearly louder claps than waking
             bool busy = Native.IdleMs() < d.SequenceMs + 150; Ui(() => Claps(n, lv, busy, soft)); };
        var m = new ContextMenuStrip();
        m.Items.Add("Light sleep now", null, (s, e) => LightSleep(true));
        m.Items.Add("Test my claps (20 sec)", null, (s, e) => BeginTest());
        var sens = new ToolStripMenuItem("Sensitivity");
        foreach (var k in new[] { "High", "Normal", "Low" }) {
            string key = k;
            sens.DropDownItems.Add(new ToolStripMenuItem(k, null, (s, e) => { using (var r = Registry.CurrentUser.CreateSubKey(Cfg)) r.SetValue("Sensitivity", key); mic.MinLevel = Level(); if (mic.Det != null) mic.Det.MinLevel = mic.MinLevel; }));
        }
        sens.DropDownOpening += (s, e) => { foreach (ToolStripMenuItem i in sens.DropDownItems) i.Checked = i.Text == Sens(); };
        m.Items.Add(sens);
        var auto = new ToolStripMenuItem("Start with Windows");
        auto.Click += (s, e) => { using (var r = Registry.CurrentUser.CreateSubKey(RunKey)) { if (r.GetValue("ClapWake") == null) r.SetValue("ClapWake", "\"" + Application.ExecutablePath + "\""); else r.DeleteValue("ClapWake"); } };
        m.Items.Add(auto);
        m.Opening += (s, e) => { using (var r = Registry.CurrentUser.CreateSubKey(RunKey)) auto.Checked = r.GetValue("ClapWake") != null; };
        var triple = new ToolStripMenuItem("Triple clap to light sleep (mic stays on)");
        triple.Click += (s, e) => { using (var r = Registry.CurrentUser.CreateSubKey(Cfg)) r.SetValue("TripleClap", TripleOn() ? "Off" : "On"); UpdateMic(); };
        m.Items.Add(triple); m.Opening += (s, e) => triple.Checked = TripleOn();
        var voice = new ToolStripMenuItem("Voice commands (Chanakya ...)");
        voice.Click += (s, e) => { using (var r = Registry.CurrentUser.CreateSubKey(Cfg)) r.SetValue("Voice", VoiceOn() ? "Off" : "On"); SetVoice(); UpdateMic(); };
        m.Items.Add(voice); m.Opening += (s, e) => voice.Checked = VoiceOn();
        m.Items.Add("Exit", null, (s, e) => { tray.Visible = false; mic.Stop(); Application.Exit(); });
        tray.Icon = MakeIcon(); tray.Text = "Clap Wake"; tray.ContextMenuStrip = m; tray.Visible = true;
        testTimer.Interval = 20000; testTimer.Tick += (s, e) => EndTest();
        var h = Handle;
        SystemEvents.SessionSwitch += (s, e) => { if (e.Reason == SessionSwitchReason.SessionLock) { locked = true; Control.Rest(); } else if (e.Reason == SessionSwitchReason.SessionUnlock) locked = false; };
        SetVoice();
        var g = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47"); // console display state
        if (Native.RegisterPowerSettingNotification(h, ref g, 0) == IntPtr.Zero) Log("display notification failed");
        ThreadPool.RegisterWaitForSingleObject(sleepEv, (o, t) => Ui(() => LightSleep(true)), null, -1, false);
        ThreadPool.RegisterWaitForSingleObject(pingEv, (o, t) => Ui(() => LightSleep(false)), null, -1, false);
        wakeEv = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\ClapWake.Wake");
        ThreadPool.RegisterWaitForSingleObject(wakeEv, (o, t) => Ui(() => { Log("simulated clap"); if (display == 0) Wake(0); }), null, -1, false);
        Log("started");
        if (sleepNow) LightSleep(true);
    }
    protected override void SetVisibleCore(bool v) { base.SetVisibleCore(false); }
    void Ui(Action a) { try { BeginInvoke(a); } catch { } }
    static bool VoiceOn() { using (var r = Registry.CurrentUser.CreateSubKey(Cfg)) return (string)r.GetValue("Voice", "On") == "On"; }
    void SetVoice() {
        var old = mic.Speech; mic.Speech = null; if (old != null) old.Dispose();
        if (!VoiceOn()) return;
        try {
            var v = new Voice();
            v.OnCommand = (id, c) => { Spoke(); Ui(() => Command(id, c)); };
            v.OnUnsure = (id, c) => { Spoke(); Log("voice unsure: " + id + " " + c.ToString("F2")); };
            v.OnStatus = Log; v.OnNote = Log; v.Playing = Commands.MediaPlaying; v.OnDictation = (x, w) => { Spoke(); Control.Text(x, w); };
            mic.Speech = v;
        } catch (Exception e) { Log("voice failed to start: " + e.Message); }
    }
    void Command(string id, float conf) {
        Log("voice: " + id + " " + conf.ToString("F2"));
        if (locked && id != "unlock" && id != "sleep" && id != "next" && id != "previous" && id != "pause" && id != "music" && !id.StartsWith("volume")) { Log("  ignored: PC is locked"); return; }
        try { new System.Media.SoundPlayer(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\Media\\Speech On.wav").Play(); } catch { }
        if (id == "stop" || id == "close" || id == "control") { Control.Log = Log; Control.Tell = x => Ui(() => tray.ShowBalloonTip(3000, "Chanakya", x, ToolTipIcon.Info)); }
        if (id == "stop") { Control.Interrupt(); return; }
        if (id == "close") { Control.Close(); return; }
        if (id == "mute" || id == "unmute") { Control.Mute(id == "mute"); return; }
        if (id == "cancel" || id == "clear") {
            if (Control.Active) Control.Cancel(); else if (id == "clear") { Log("  clear: only during take control"); tray.ShowBalloonTip(3000, "Chanakya", "To show the desktop, say \"Chanakya clear all\".", ToolTipIcon.Info); }
            return;
        }
        if (id == "control") {
            if (Control.Active) { Control.Tell("Already listening. Finish your request with \"go\"."); return; }
            Control.OnEnd = () => { var sp = mic.Speech; if (sp != null) sp.Dictate = false; };
            Control.Playing = Commands.MediaPlaying; 
            Control.Start(); if (mic.Speech != null) mic.Speech.Dictate = true; return;
        }
        if (id == "sleep") { if (display != 0) LightSleep(true); return; }
        var t = new Thread(() => { try { string r = Commands.Run(id); Log("  " + id + ": " + r); if (id.Contains(":")) Ui(() => tray.ShowBalloonTip(3000, "Chanakya", char.ToUpper(r[0]) + r.Substring(1), ToolTipIcon.Info)); } catch (Exception e) { Log("  " + id + " failed: " + e.Message); } });
        t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start();
    }
    static bool TripleOn() { using (var r = Registry.CurrentUser.CreateSubKey(Cfg)) return (string)r.GetValue("TripleClap", "On") == "On"; }
    // Screen off: wait for 2 claps. Screen on: wait for 3, if enabled. Testing: report either.
    void UpdateMic() {
        mic.Needed = testing ? 0 : display == 0 ? 2 : 3;
        Native.SetThreadExecutionState(display == 0 ? 0x80000001 : 0x80000000);   // no real sleep while the screen is off
        if (testing || display == 0 || TripleOn() || VoiceOn()) mic.Start(); else mic.Stop();
    }
    static string Sens() { using (var r = Registry.CurrentUser.CreateSubKey(Cfg)) return (string)r.GetValue("Sensitivity", "Normal"); }
    static double Level() { string s = Sens(); return s == "High" ? 0.008 : s == "Low" ? 0.05 : 0.02; }
    static Icon MakeIcon() {
        using (var b = new Bitmap(32, 32)) {
            using (var g = Graphics.FromImage(b)) {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillEllipse(Brushes.DarkSlateBlue, 0, 0, 31, 31);
                using (var p = new Pen(Color.White, 4)) { g.DrawLine(p, 11, 8, 11, 24); g.DrawLine(p, 20, 8, 20, 24); }
            }
            return Icon.FromHandle(b.GetHicon());
        }
    }
    void LightSleep(bool pause, int delay = 1200) {
        if (testing) EndTest();
        if (pause) ThreadPool.QueueUserWorkItem(o => PauseMedia());
        var t = new System.Windows.Forms.Timer { Interval = delay };   // let the mouse settle first
        t.Tick += (s, e) => { t.Dispose(); Log("screen off requested"); Native.PostMessage(Handle, 0x112, (IntPtr)0xF170, (IntPtr)2); };
        t.Start();
    }
    static T Wait<T>(IAsyncOperation<T> op) { for (int i = 0; i < 100 && op.Status == AsyncStatus.Started; i++) Thread.Sleep(20); return op.GetResults(); }
    static readonly System.Collections.Generic.List<GlobalSystemMediaTransportControlsSession> paused = new System.Collections.Generic.List<GlobalSystemMediaTransportControlsSession>();
    // Resumes only what light sleep paused, and only if it is still paused.
    static void ResumeMedia() {
        GlobalSystemMediaTransportControlsSession[] list;
        lock (paused) { list = paused.ToArray(); paused.Clear(); }
        foreach (var s in list)
            try {
                if (s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
                    Log("resume " + s.SourceAppUserModelId + ": " + Wait(s.TryPlayAsync()));
            } catch (Exception e) { Log("media resume failed: " + e.Message); }
    }
    static void PauseMedia() {
        lock (paused) paused.Clear();
        try {
            foreach (var s in Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync()).GetSessions())
                if (s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing && Wait(s.TryPauseAsync())) lock (paused) { paused.Add(s); Log("paused " + s.SourceAppUserModelId); }
        } catch (Exception e) { Log("media pause failed: " + e.Message); }
    }
    readonly ClapGate gate = new ClapGate(); static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    static long Now() { return clock.ElapsedMilliseconds; }
    void Spoke() { Ui(() => { if (gate.Speech(Now())) Log("  claps ignored: that was speech"); }); }
    void Claps(int n, string levels, bool busy, bool soft) {
        Log(n + " claps, levels " + levels + (busy ? "(keyboard or mouse in use)" : "") + (soft ? "(soft)" : ""));
        if (testing) { testHits++; System.Media.SystemSounds.Asterisk.Play(); tray.ShowBalloonTip(2000, "Clap Wake", "Heard " + n + " claps (" + (n == 2 ? "wake" : soft ? "too soft for light sleep, clap louder" : "light sleep") + ")", ToolTipIcon.Info); }
        else if (display == 0) { if (n == 2) Wake(0); }
        else if (n == 3 && !busy && !soft && TripleOn()) {
            if (!gate.Claps(Now())) { Log("  ignored: that was speech"); return; }
            var t = new System.Windows.Forms.Timer { Interval = 100 };
            t.Tick += (s, e) => { var v = mic.Speech; if (!gate.Waiting) t.Dispose(); else if (gate.Ready(Now(), v != null && v.Busy)) { t.Dispose(); if (display != 0) LightSleep(true, 300); } };
            t.Start();
        }
    }
    void Wake(int attempt) {
        Native.SetThreadExecutionState(2);
        Native.mouse_event(1, 1, 0, 0, UIntPtr.Zero); Native.mouse_event(1, -1, 0, 0, UIntPtr.Zero);
        if (attempt == 1) Native.PostMessage(Handle, 0x112, (IntPtr)0xF170, (IntPtr)(-1));
        var t = new System.Windows.Forms.Timer { Interval = 700 };
        t.Tick += (s, e) => { t.Dispose(); if (display == 0) { if (attempt < 4) Wake(attempt + 1); else Log("wake failed"); } };
        t.Start();
    }
    void BeginTest() {
        testing = true; testHits = 0; UpdateMic(); if (mic.Det != null) { mic.Det.Peak = 0; mic.Det.SingleClaps = 0; } testTimer.Stop(); testTimer.Start();
        tray.ShowBalloonTip(4000, "Clap Wake", "Listening for 20 seconds. Clap 2 or 3 times, about half a second apart.", ToolTipIcon.Info);
    }
    void EndTest() {
        testTimer.Stop(); testing = false; var d = mic.Det;
        string msg = "Patterns heard: " + testHits + ". Total claps: " + (d == null ? 0 : d.SingleClaps) + ".";
        if (d != null) { if (d.Peak < 0.0005) msg += " The mic is almost silent: check its mute switch."; else if (testHits == 0) msg += " Try Sensitivity > High."; Log("test: " + msg + " peak=" + d.Peak.ToString("F4")); }
        UpdateMic();
        tray.ShowBalloonTip(5000, "Clap Wake", msg, ToolTipIcon.Info);
    }
    protected override void WndProc(ref Message m) {
        if (m.Msg == 0x218 && (int)m.WParam == 0x8013) {
            int was = display; display = Marshal.ReadInt32(m.LParam, 20);
            if (was == 0 && display == 1) ThreadPool.QueueUserWorkItem(o => ResumeMedia());
            Log("display " + (display == 0 ? "off" : display == 1 ? "on" : "dimmed"));
            UpdateMic();
        }
        base.WndProc(ref m);
    }
    [STAThread] static void Main(string[] a) {
        bool sleep = Array.IndexOf(a, "--sleep") >= 0, off = Array.IndexOf(a, "--screen-off") >= 0, first;
        using (var mx = new Mutex(true, "Local\\ClapWake", out first)) {
            if (!first) {
                EventWaitHandle e;
                if ((sleep || off) && EventWaitHandle.TryOpenExisting(sleep ? "Local\\ClapWake.Sleep" : "Local\\ClapWake.ScreenOff", out e)) e.Set();
                return;
            }
            // Do not pass a parent Claude session's variables on to terminals opened by voice.
            foreach (string k in new System.Collections.ArrayList(Environment.GetEnvironmentVariables().Keys))
                if (k.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) && Environment.GetEnvironmentVariable(k, EnvironmentVariableTarget.User) == null && Environment.GetEnvironmentVariable(k, EnvironmentVariableTarget.Machine) == null) Environment.SetEnvironmentVariable(k, null);
            Application.EnableVisualStyles();
            Application.Run(new App(sleep));
        }
    }
}
