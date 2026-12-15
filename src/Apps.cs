using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
// "Close <app>": asks every window of the best matching open app to close, as its X button would. Never force-quits.
static class Apps {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int n);
    class App { public string name; public List<string> names = new List<string>(); public List<IntPtr> wins = new List<IntPtr>(); }
    static readonly string[] Skip = { "clapwake", "textinputhost", "shellexperiencehost", "startmenuexperiencehost", "searchhost", "nvidia overlay", "lockapp" };
    static readonly Dictionary<string, string> Also = new Dictionary<string, string> { { "explorer", "file explorer|files|explorer|file manager|folder" }, { "code", "vs code|visual studio code|code" }, { "windowsterminal", "terminal|windows terminal|command prompt" }, { "chrome", "chrome|google chrome|browser" }, { "msedge", "edge|microsoft edge" }, { "winword", "word|microsoft word" }, { "powerpnt", "powerpoint" }, { "ms-teams", "teams|microsoft teams" }, { "taskmgr", "task manager" } };
    static List<App> Running() {
        var d = new Dictionary<string, App>();
        EnumWindows((h, l) => {
            if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero) return true; int cloaked; if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
            var t = new StringBuilder(300); GetWindowText(h, t, 300); if (t.Length == 0) return true; var c = new StringBuilder(64); GetClassName(h, c, 64);
            int pid; GetWindowThreadProcessId(h, out pid); string p, desc = ""; try { var pr = Process.GetProcessById(pid); p = pr.ProcessName.ToLowerInvariant(); try { desc = (pr.MainModule.FileVersionInfo.FileDescription ?? "").Trim(); } catch { } } catch { return true; }
            if (Array.IndexOf(Skip, p) >= 0 || (p == "explorer" && c.ToString() != "CabinetWClass")) return true;
            bool store = p == "applicationframehost"; string key = store ? "store:" + t : p; App a;
            if (!d.TryGetValue(key, out a)) {
                a = new App { name = store ? t.ToString() : desc != "" ? desc : p }; string also;
                if (store) a.names.Add(t.ToString()); else { a.names.Add(p); if (desc != "") a.names.Add(desc); if (Also.TryGetValue(p, out also)) a.names.AddRange(also.Split('|')); } d[key] = a;
            }
            a.wins.Add(h); return true;
        }, IntPtr.Zero);
        return new List<App>(d.Values);
    }
    static double Fit(string z, App a) {
        double best = 0;
        foreach (var n in a.names) { var w = n.Split(' '); for (int i = 0; i < w.Length; i++) { double s = Matcher.Sound(string.Join("", w, i, w.Length - i)) == z ? 1 : Matcher.Sim(z, Matcher.Sound(string.Join("", w, i, w.Length - i))); if (i > 0) s -= 0.02; best = Math.Max(best, s); } best = Math.Max(best, Matcher.Sound(w[0]) == z ? 0.97 : 0); }
        return best;
    }
    public static string Find(string said, out List<IntPtr> wins) {
        said = Regex.Replace(Matcher.Latin(said).Trim(), @"^(the|my)\s+|(\s+(app|application|window|please|ap|ep))+$", "", RegexOptions.IgnoreCase); string z = Matcher.Sound(said); App pick = null; double top = 0.7;
        foreach (var a in Running()) { double s = Fit(z, a); if (s > top) { top = s; pick = a; } }
        wins = pick == null ? null : pick.wins; return pick == null ? null : pick.name;
    }
    public static string Close(string said) {
        List<IntPtr> w; string name = Find(said, out w); if (name == null) return "no open app called " + said;
        foreach (var h in w) PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
        for (int i = 0; i < 20; i++) { Thread.Sleep(150); if (!w.Exists(h => IsWindow(h) && IsWindowVisible(h))) return "closed " + name; }
        return name + " is still open, it may be asking you something";
    }
}
