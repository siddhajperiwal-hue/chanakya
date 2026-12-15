using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;

// What each voice command does. Runs on a background STA thread.
static class Commands {
    [DllImport("user32")] static extern bool LockWorkStation();
    [DllImport("user32")] static extern IntPtr GetTopWindow(IntPtr h);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class DeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumerator_ { int Skip(); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice d); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice { [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVolume { int a(); int b(); int c(); int d(); [PreserveSig] int SetMasterVolumeLevelScalar(float v, ref Guid ctx); int e(); [PreserveSig] int GetMasterVolumeLevelScalar(out float v); }
    static IVolume Vol() {
        IDevice d; Marshal.ThrowExceptionForHR(((IEnumerator_)new DeviceEnumerator()).GetDefaultAudioEndpoint(0, 1, out d));
        object o; var iid = typeof(IVolume).GUID; Marshal.ThrowExceptionForHR(d.Activate(ref iid, 23, IntPtr.Zero, out o)); return (IVolume)o;
    }
    public static int GetVolume() { float v; Marshal.ThrowExceptionForHR(Vol().GetMasterVolumeLevelScalar(out v)); return (int)Math.Round(v * 100); }
    public static void SetVolume(int p) { var g = Guid.Empty; Marshal.ThrowExceptionForHR(Vol().SetMasterVolumeLevelScalar(p / 100f, ref g)); }

    static T Wait<T>(IAsyncOperation<T> op) { for (int i = 0; i < 250 && op.Status == AsyncStatus.Started; i++) Thread.Sleep(20); return op.GetResults(); }
    static GlobalSystemMediaTransportControlsSession Session(bool spotifyOnly) {
        var m = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
        foreach (var s in m.GetSessions()) if (s.SourceAppUserModelId.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0) return s;
        return spotifyOnly ? null : m.GetCurrentSession();
    }
    static bool Playing(GlobalSystemMediaTransportControlsSession s) { return s != null && s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
    public static bool MediaPlaying() {
        try { foreach (var s in Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync()).GetSessions()) if (Playing(s)) return true; } catch { }
        return false;
    }
    public static string NowPlaying(bool spotifyOnly) { try { var s = Session(spotifyOnly); if (s == null) return ""; var p = Wait(s.TryGetMediaPropertiesAsync()); return p.Title + " by " + p.Artist; } catch { return ""; } }
    static string Previous() {
        var s = Session(false); if (s == null) return "nothing to go back to"; string was = NowPlaying(false); Wait(s.TrySkipPreviousAsync());
        for (int i = 0; i < 6; i++) { Thread.Sleep(150); if (NowPlaying(false) != was) return "now " + NowPlaying(false); }
        Wait(s.TrySkipPreviousAsync()); Thread.Sleep(800); return "now " + NowPlaying(false);   // the first press only restarts a song that is under way
    }
    static string Music() {
        Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true });
        for (int i = 0; i < 40; i++) {                        // Spotify can take a while to start
            var s = Session(true);
            if (Playing(s)) return "playing";
            if (s != null) Wait(s.TryPlayAsync());
            else if (i >= 12 && i % 6 == 0)                   // no media session yet: ask its window to play
                foreach (var p in Process.GetProcessesByName("Spotify")) if (p.MainWindowHandle != IntPtr.Zero) PostMessage(p.MainWindowHandle, 0x319, IntPtr.Zero, (IntPtr)(46 << 16));
            Thread.Sleep(500);
        }
        return "Spotify opened but did not start playing";
    }
    // Folder of the frontmost open File Explorer window, else the Desktop.
    public static string CurrentFolder() {
        string fallback = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        try {
            var wins = new List<KeyValuePair<long, string[]>>();
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            foreach (dynamic w in (IEnumerable)shell.Windows())
                try { string p = w.Document.Folder.Self.Path, n = w.LocationName; if (Directory.Exists(p)) wins.Add(new KeyValuePair<long, string[]>((long)w.HWND, new[] { p, n })); } catch { }
            for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, 2)) {
                if (!IsWindowVisible(h) || IsIconic(h)) continue;
                var c = new StringBuilder(64); GetClassName(h, c, 64); if (c.ToString() != "CabinetWClass") continue;
                var t = new StringBuilder(512); GetWindowText(h, t, 512); string title = t.ToString(), any = null;
                foreach (var w in wins) if (w.Key == h.ToInt64()) { if (title.StartsWith(w.Value[1], StringComparison.OrdinalIgnoreCase) || title.StartsWith(w.Value[0], StringComparison.OrdinalIgnoreCase)) return w.Value[0]; any = any ?? w.Value[0]; }   // tabs share a window: match the title
                if (any != null) return any;
            }
        } catch { }
        return fallback;
    }
    static string OpenTerminal(string program) {
        string dir = CurrentFolder(), arg = dir.EndsWith(@"\") ? dir + "." : dir;
        Process.Start(new ProcessStartInfo("wt.exe", "-w new -d \"" + arg.Replace(";", @"\;") + "\" powershell.exe -NoExit -Command " + program) { UseShellExecute = true });
        return "in " + dir;
    }
    public static string Run(string id) {
        if (id.StartsWith("volume ")) { SetVolume(int.Parse(id.Substring(7))); return "now " + GetVolume(); }
        if (id.StartsWith("play:")) return Spotify.Play(id.Substring(5));
        if (id.StartsWith("open:")) return Apps.Open(id.Substring(5));
        if (id.StartsWith("close:")) return Apps.Close(id.Substring(6));
        switch (id) {
            case "next": var s = Session(false); return s == null ? "nothing to skip" : "skipped: " + Wait(s.TrySkipNextAsync());
            case "previous": return Previous();
            case "pause": int n = 0; foreach (var a in Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync()).GetSessions()) if (Playing(a) && Wait(a.TryPauseAsync())) n++; return n == 0 ? "nothing is playing" : "paused " + n;
            case "chrome": Process.Start(new ProcessStartInfo("chrome.exe") { UseShellExecute = true }); return "opened";
            case "unlock":                                    // a SYSTEM task types the PIN; it does nothing unless the PC is locked
                using (var p = Process.Start(new ProcessStartInfo("schtasks.exe", "/run /tn ClapWakeUnlock") { UseShellExecute = false, CreateNoWindow = true })) { p.WaitForExit(5000); return p.HasExited && p.ExitCode == 0 ? "asked helper" : "helper not available"; }
            case "lock": return LockWorkStation() ? "locked" : "failed";
            case "clear all": dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")); sh.MinimizeAll(); if (Control.Active) { Thread.Sleep(600); Control.Place(); } return "minimised";
            case "music": return Music();
            case "claude": case "codex": return OpenTerminal(id);
        }
        return "unknown";
    }
}
