using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
// "Take control": a spoken conversation with Claude running in a small terminal window at the bottom left.
// Text goes straight into that terminal's input, so no window needs to be in front.
public static class Control {
    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)] struct REC { [FieldOffset(0)] public ushort type; [FieldOffset(4)] public int down; [FieldOffset(8)] public ushort rep; [FieldOffset(10)] public ushort vk; [FieldOffset(12)] public ushort scan; [FieldOffset(14)] public char ch; [FieldOffset(16)] public uint state; }
    [StructLayout(LayoutKind.Sequential)] struct INFO { public short w, h, cx, cy; public ushort attr; public short l, t, r, b, mw, mh; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("kernel32", SetLastError = true)] static extern bool AttachConsole(int pid);
    [DllImport("kernel32")] static extern bool FreeConsole();
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileW(string n, uint a, uint sh, IntPtr sa, uint cd, uint f, IntPtr t);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WriteConsoleInputW(IntPtr h, REC[] r, int n, out int done);
    [DllImport("kernel32")] static extern bool GetConsoleScreenBufferInfo(IntPtr h, out INFO i);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool ReadConsoleOutputCharacterW(IntPtr h, [Out] char[] b, int n, int coord, out int done);

    const string Title = "Chanakya assistant", Mark = "--effort low --append-system-prompt"; const int QuietMs = 300000;
    struct Item { public string text; public bool wake; public char cmd; }
    static readonly BlockingCollection<Item> q = new BlockingCollection<Item>(); static readonly object con = new object(); static int pid, turn;
    public static volatile bool Active; public static Action<string> Log = s => { }, Tell = s => { };
    public static Action OnEnd = () => { }; public static Func<bool> Playing = () => false;

    public static void Start() {
        if (Active) return; Item x; while (q.TryTake(out x)) { }
        Active = true; new Thread(Work) { IsBackground = true }.Start();
    }
    public static void Text(string s, bool wake) { if (Active) q.Add(new Item { text = s, wake = wake }); }
    // "close": ends the conversation and closes Claude, even if listening had already ended.
    public static void Close() {
        if (Active) { q.Add(new Item { cmd = 's' }); return; }
        new Thread(() => { try { if (CloseAll(0)) { Log("  control: Claude closed"); Tell("Claude closed"); } } catch (Exception e) { Log("  control: close failed: " + e.Message); } }) { IsBackground = true }.Start();
    }
    // "stop": interrupts what Claude is doing. The conversation goes on.
    public static void Interrupt() {
        if (Active) { q.Add(new Item { cmd = 'x' }); return; }
        new Thread(() => { try { pid = FindClaude(); if (pid != 0) Halt(0); } catch (Exception e) { Log("  control: stop failed: " + e.Message); } }) { IsBackground = true }.Start();
    }
    static volatile bool running = true;                                        // a request was sent and not interrupted yet
    static void Halt(int typed) {
        if (!running || Finished(Screen())) { Log("  control: nothing to stop"); Tell("Claude is not doing anything right now. Say \"close\" to end."); return; }
        running = false; turn++; Keys("\x1b"); Thread.Sleep(400);               // one Esc only: two in a row open another menu
        if (typed == 0) Keys("\x15");                                           // Claude may put the stopped request back in the box
        Log("  control: stopped Claude"); Tell("Stopped. Say your next request.");
    }
    public static void Rest() { if (Active) q.Add(new Item { cmd = 'r' }); }          // stop listening but keep the session
    public static void Mute(bool on) { if (Active) q.Add(new Item { cmd = on ? 'm' : 'u' }); }
    // Plain "mute" / "unmute". While muted, any very short phrase ending in "mute" counts as unmute.
    public static char MuteWord(string s, bool muted) {
        if (muted) return Regex.IsMatch(s, @"^\W*(\w+\W+){0,2}(un|an|on)?-?mute\W*$", RegexOptions.IgnoreCase) ? 'u' : '\0';
        return Regex.IsMatch(s, @"^\W*mute(\W+(me|yourself|mic|microphone))?\W*$", RegexOptions.IgnoreCase) ? 'm' : '\0';
    }
    public static void Cancel() { if (Active) q.Add(new Item { cmd = 'c' }); }
    // Extra instructions for Claude, editable in take-control-prompt.txt next to the app.
    static string Prompt() {
        try { return Regex.Replace(System.IO.File.ReadAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "take-control-prompt.txt")), @"\s+", " ").Replace('"', '\'').Replace(';', ',').Replace('\\', '/').Trim(); } catch { return "The user speaks and speech recognition types their words, which may be distorted. Do what they say on this PC."; }
    }
    // A control word said on its own: 'x' stop, 's' close, 'c' clear or cancel, '\0' none.
    public static char Word(string s) {
        if (Regex.IsMatch(s, @"^\W*(\w+[\s,]+)?close(\s+(the\s+)?(chat|claude|chanakya|assistant|conversation))?\W*$", RegexOptions.IgnoreCase)) return 's';
        char w = Word0(s); return w == 's' ? 'x' : w;
    }
    static char Word0(string s) { var m = Regex.Match(s.Trim(), @"^(\w+[\s,]+)?(stop|cancel|clear(?=[\s.!]*$|\s+(it|that|this|all|text|everything)[\s.!]*$))(\s+\w+)?[\s.!]*$", RegexOptions.IgnoreCase); return m.Success && (m.Groups[4].Length == 0 || m.Groups[2].Value.ToLower() == "clear") ? char.ToLower(m.Groups[2].Value[0]) : '\0'; }
    static readonly Regex GoEnd = new Regex(@"(^|[\s,.;:!?-]+)(send\s+)?go[\s.!?,]*$", RegexOptions.IgnoreCase);
    // Splits off a final "go". Returns the cleaned text.
    public static string Clean(string s, bool first, out bool go) {
        s = Regex.Replace(s, @"[\p{C}]+", " ").Trim(); var m = GoEnd.Match(s); go = m.Success; if (go) s = s.Substring(0, m.Index).Trim();
        if (first) s = s.TrimStart('/', '!', '#', '@', '&', '?', '.', ',', ' ');  // these mean special things to Claude at the start
        return s;
    }

    [DllImport("user32")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    static List<int> Sessions() {                                               // newest first
        var l = new List<KeyValuePair<string, int>>();
        using (var s = new ManagementObjectSearcher("SELECT ProcessId, CommandLine, CreationDate FROM Win32_Process WHERE Name='claude.exe'")) foreach (ManagementObject o in s.Get()) { var c = o["CommandLine"] as string; if (c != null && c.Contains(Mark)) l.Add(new KeyValuePair<string, int>((string)o["CreationDate"], (int)(uint)o["ProcessId"])); }
        l.Sort((a, b) => string.CompareOrdinal(b.Key, a.Key)); return l.ConvertAll(x => x.Value);
    }
    // Closes every assistant session except one (0 = close all). Returns whether anything was open.
    static bool CloseAll(int keep) {
        lock (con) {                                                            // never while attached to a console that is closing
            var l = Sessions(); l.Remove(keep); if (l.Count == 0) return false; turn++;
            if (keep == 0) EnumWindows((h, p) => {
                var c = new StringBuilder(64); GetClassName(h, c, 64); var w = new StringBuilder(128); GetWindowText(h, w, 128);
                if (c.ToString() == "CASCADIA_HOSTING_WINDOW_CLASS" && w.ToString() == Title) PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero); return true;
            }, IntPtr.Zero);
            foreach (int id in l) try { var p = Process.GetProcessById(id); if (!p.WaitForExit(keep == 0 ? 3000 : 0)) p.Kill(); } catch { }
            return true;
        }
    }
    static int FindClaude() { var l = Sessions(); return l.Count > 0 ? l[0] : 0; }
    static bool Alive() { try { return pid != 0 && !Process.GetProcessById(pid).HasExited; } catch { return false; } }
    // Runs something while briefly connected to Claude's own terminal.
    static T With<T>(string dev, Func<IntPtr, T> f, T bad) {
        lock (con) {
            if (!AttachConsole(pid)) return bad;
            try { var h = CreateFileW(dev, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); if (h == new IntPtr(-1)) return bad; try { return f(h); } finally { CloseHandle(h); } } finally { FreeConsole(); }
        }
    }
    static bool Keys(string s) {
        var r = new REC[s.Length * 2];
        for (int i = 0; i < r.Length; i++) { char c = s[i / 2]; r[i] = new REC { type = 1, down = i % 2 == 0 ? 1 : 0, rep = 1, ch = c, vk = (ushort)(c == '\r' ? 0x0D : 0), scan = (ushort)(c == '\r' ? 0x1C : 0) }; }
        return With("CONIN$", h => { int d; return WriteConsoleInputW(h, r, r.Length, out d) && d == r.Length; }, false);
    }
    public static string Screen() {
        return With("CONOUT$", h => {
            INFO i; if (!GetConsoleScreenBufferInfo(h, out i)) return ""; int w = i.w; var sb = new StringBuilder(); var b = new char[w];
            for (int y = i.t; y <= i.b; y++) { int d; if (ReadConsoleOutputCharacterW(h, b, w, y << 16, out d)) sb.Append(new string(b, 0, d).Replace("\0", "").TrimEnd()).Append('\n'); } return sb.ToString();
        }, "");
    }
    static bool Asking() { return Regex.IsMatch(Screen(), "[\u276F>]\\s*\\d\\.\\s"); }   // a menu such as a permission question
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int l, t, r, b; }
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
    // Small always-on-top window at the bottom left of the main screen, shown without taking the focus.
    public static void Place() {
        var a = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea; int w = Math.Min(640, a.Width / 2), h = Math.Min(360, a.Height / 2);
        EnumWindows((hw, l) => {
            var t = new StringBuilder(128); GetWindowText(hw, t, 128); if (t.ToString() != Title || !IsWindowVisible(hw)) return true;
            if (IsIconic(hw)) ShowWindow(hw, 4); SetWindowPos(hw, new IntPtr(-1), a.Left, a.Bottom - h, w, h, 0x10); return true;
        }, IntPtr.Zero);
    }
    static bool Launch() {
        string dir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); IntPtr front = GetForegroundWindow();
        const string NoHistory = "CLAUDE_CODE_SKIP_PROMPT_HISTORY";              // keeps these conversations out of /resume; only for this launch
        Environment.SetEnvironmentVariable(NoHistory, "1");
        try {
            Process.Start(new ProcessStartInfo("wt.exe", "-w new --title \"" + Title + "\" --suppressApplicationTitle -d \"" + dir + "\" claude " + Mark + " \"" + Prompt() + "\"") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized });
        } finally { Environment.SetEnvironmentVariable(NoHistory, null); }
        var w = Stopwatch.StartNew(); pid = 0;
        while (w.ElapsedMilliseconds < 15000 && pid == 0) { Thread.Sleep(100); pid = FindClaude(); }
        Place(); if (front != IntPtr.Zero && GetForegroundWindow() != front) SetForegroundWindow(front);
        if (pid == 0) return false;
        while (w.ElapsedMilliseconds < 20000 && Screen().IndexOf('\u276F') < 0) Thread.Sleep(100);
        Place(); Thread.Sleep(300); Log("  control: Claude ready after " + w.ElapsedMilliseconds + " ms"); return true;
    }
    // Waits for Claude to finish, then shows its last message as a notification.
    static void Reply(int my) {
        try {
            string last = ""; int same = 0; bool asked = false; Thread.Sleep(500);
            for (int i = 0; i < 1200 && my == turn && Alive(); i++) {
                Thread.Sleep(250); string s = Screen();
                if (!asked && Regex.IsMatch(s, "[\u276F>]\\s*\\d\\.\\s")) { asked = true; Tell("Claude needs you to choose something. Click the Chanakya window and choose."); }
                if (s == last && s != "") same++; else { same = 0; last = s; }
                if (same < 8 && !Finished(s)) continue;                                          // the screen keeps moving while Claude works
                string r = LastMessage(s); if (r == "") { if (same > 40) return; continue; }
                return;                                                         // the reply is visible in the small window
            }
        } catch (Exception e) { Log("  control: reply not shown: " + e.Message); }
    }
    // Claude prints a line like "Brewed for 3s - done 5:42 PM" under a finished answer.
    static bool Finished(string s) { var m = Regex.Matches(s, "(?m)^\\s*\u276F\\s+\\S"); int from = 0; foreach (Match x in m) { int e = s.IndexOf('\n', x.Index), p = s.LastIndexOf('\n', Math.Max(0, x.Index)); if (p <= 0 || !s.Substring(s.LastIndexOf('\n', p - 1) + 1, p - s.LastIndexOf('\n', p - 1) - 1).Contains("\u2500\u2500\u2500")) from = x.Index; } return Regex.IsMatch(s.Substring(from), "(?m)^\\s*\\S .* for .*\\bdone \\d"); }
    public static string LastMessage(string screen) {
        var L = screen.Split('\n'); int at = -1, user = -1;
        for (int i = 0; i < L.Length; i++) { if (Regex.IsMatch(L[i], "^\\s*[\u25CF\u23FA]\\s")) at = i; else if (Regex.IsMatch(L[i], "^\\s*\u276F\\s+\\S") && !(i > 0 && L[i - 1].Contains("\u2500\u2500\u2500"))) user = i; }
        if (at < 0 || at < user) return "";
        var sb = new StringBuilder(L[at].Trim().Substring(1).Trim());
        for (int i = at + 1; i < L.Length && L[i].Trim() != "" && !Regex.IsMatch(L[i], "^\\s*[\u273B\u2722\u2733\u2736\u00B7\u2500\u276F*]"); i++) sb.Append(' ').Append(L[i].Trim());
        return sb.ToString();
    }
    static void Erase(ref int n) { if (n > 0 && Alive()) Keys(new string('\x7f', n)); n = 0; }
    static void EraseAll(ref int n) { Erase(ref n); if (Alive()) Keys("\x15"); }              // Ctrl+U: also removes anything typed by hand     // removes text that was typed but not sent
    static void Work() {
        int typed = 0; bool open = true, close = false, muted = false; string end = "conversation ended";   // typed: characters waiting in Claude's box
        try {
            pid = FindClaude(); if (pid != 0) { CloseAll(pid); Place(); Log("  control: rejoined the open session"); } else if (!Launch()) { end = "Claude did not open"; return; }
            Tell("Listening. Finish each request with \"go\". \"Stop\" interrupts Claude, \"close\" ends.");
            while (true) {
                Item it; if (!q.TryTake(out it, muted ? QuietMs * 12 : QuietMs)) { end = "nothing heard for a while, conversation ended"; return; }
                if (it.cmd == 's') { close = true; return; }
                if (it.cmd == 'r') return;
                if (!Alive()) { end = "Claude was closed, conversation ended"; return; }
                char mw = it.cmd == '\0' ? ((muted || open || !Playing()) ? MuteWord(it.text, muted) : '\0') : it.cmd;
                if (mw == 'm') { if (!muted) { muted = true; Log("  control: muted"); Tell("Muted. Say \"unmute\" to carry on."); } continue; }
                if (mw == 'u') { if (muted) { muted = false; open = true; Log("  control: unmuted"); Tell("Listening again."); } continue; }
                if (muted && it.cmd == '\0') continue;
                if (it.cmd == '\0' && !open) {                                  // between requests
                    if (it.wake) open = true; else if (Playing()) continue; else open = true;   // music on: needs "Chanakya" first
                }
                char w = it.cmd == 'c' || it.cmd == 'x' ? it.cmd : Word(it.text); if (w == 's') { close = true; return; }
                if (w == 'x') { open = true; Halt(typed); continue; }
                if (w == 'c') { EraseAll(ref typed); Log("  control: request cleared"); continue; }
                bool go; string s = Clean(it.text, typed == 0, out go);
                if ((s != "" || (go && typed > 0)) && Asking()) { Tell("Claude needs you to choose something. Click the Chanakya window and choose."); continue; }
                if (s != "") { s = (typed > 0 ? " " : "") + s; if (!Keys(s)) { end = "could not reach Claude, conversation ended"; return; } typed += s.Length; }
                if (!go || typed == 0) continue;
                Thread.Sleep(150); if (!Keys("\r")) { end = "could not reach Claude, conversation ended"; return; }
                typed = 0; open = false; running = true; Log("  control: sent");
                int my = ++turn; new Thread(() => Reply(my)) { IsBackground = true }.Start();
            }
        } catch (Exception e) { end = "failed: " + e.Message; }
        finally { try { if (close) { CloseAll(0); end = "conversation ended, Claude closed"; } else Erase(ref typed); } catch (Exception e) { Log("  control: " + e.Message); } Active = false; Log("  control: " + end); Tell(end); OnEnd(); }
    }
}
