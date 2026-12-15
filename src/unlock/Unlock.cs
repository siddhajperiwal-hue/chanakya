using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
// Types the stored PIN on the Windows lock screen. Runs as SYSTEM from a scheduled task, only on request.
// "run"  (session 0): checks the PC is locked, then starts "type" on the lock screen's desktop.
// "type" (user's session): dismisses the picture, types the PIN once, presses Enter if still needed.
static class Unlock {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SI { public int cb; public string r, desktop, title; public int x, y, w, h, cw, ch, fill, flags; public short show, cbr; public IntPtr r2, i, o, e; }
    [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr p, t; public int pid, tid; }
    [StructLayout(LayoutKind.Sequential)] struct KEY { public ushort vk, scan; public uint flags, time; public IntPtr extra; public int pad1, pad2; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public KEY k; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TP { public int n; public long luid; public int attr; }
    [DllImport("kernel32")] static extern int WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32", CharSet = CharSet.Unicode)] static extern bool WTSQuerySessionInformationW(IntPtr s, int id, int cls, out IntPtr buf, out int n);
    [DllImport("wtsapi32")] static extern void WTSFreeMemory(IntPtr p);
    [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("advapi32", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, uint a, out IntPtr t);
    [DllImport("advapi32", SetLastError = true)] static extern bool DuplicateTokenEx(IntPtr t, uint a, IntPtr sa, int imp, int type, out IntPtr n);
    [DllImport("advapi32", SetLastError = true)] static extern bool SetTokenInformation(IntPtr t, int cls, ref int v, int len);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LookupPrivilegeValueW(string s, string n, out long l);
    [DllImport("advapi32", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr t, bool off, ref TP p, int n, IntPtr o, IntPtr r);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcessAsUserW(IntPtr t, string app, StringBuilder cmd, IntPtr a, IntPtr b, bool inh, uint flags, IntPtr env, string dir, ref SI si, out PI pi);
    [DllImport("user32", SetLastError = true)] static extern IntPtr OpenInputDesktop(uint f, bool inh, uint a);
    [DllImport("user32", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr d);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformationW(IntPtr h, int i, StringBuilder s, int n, out int need);
    [DllImport("user32", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32")] static extern uint MapVirtualKey(uint c, uint t);

    static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory, FailFile = Path.Combine(Dir, "fails.txt");
    static void Log(string s) { try { var p = Path.Combine(Dir, "log.txt"); if (File.Exists(p) && new FileInfo(p).Length > 100000) File.Delete(p); File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + "\r\n"); } catch { } }
    static bool Locked(int session) {
        IntPtr b; int n; if (!WTSQuerySessionInformationW(IntPtr.Zero, session, 25, out b, out n)) return false;   // WTSSessionInfoEx
        try { return Marshal.ReadInt32(b, 0) == 1 && Marshal.ReadInt32(b, 16) == 0; } finally { WTSFreeMemory(b); } // level 1, flags 0 = locked
    }
    static int Fails() { try { return DateTime.Now - File.GetLastWriteTime(FailFile) < TimeSpan.FromMinutes(30) ? int.Parse(File.ReadAllText(FailFile)) : 0; } catch { return 0; } }

    static int Run() {
        int ses = WTSGetActiveConsoleSessionId();
        if (!Locked(ses)) { Log("not locked, nothing to do"); return 1; }
        if (Fails() >= 2) { Log("paused for 30 minutes after 2 failed tries"); return 2; }
        IntPtr me, tok; if (!OpenProcessToken(GetCurrentProcess(), 0xF01FF, out me)) { Log("token error " + Marshal.GetLastWin32Error()); return 3; }
        foreach (var pr in new[] { "SeTcbPrivilege", "SeAssignPrimaryTokenPrivilege", "SeIncreaseQuotaPrivilege" }) { var tp = new TP { n = 1, attr = 2 }; if (LookupPrivilegeValueW(null, pr, out tp.luid)) AdjustTokenPrivileges(me, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero); }
        if (!DuplicateTokenEx(me, 0xF01FF, IntPtr.Zero, 2, 1, out tok) || !SetTokenInformation(tok, 12, ref ses, 4)) { Log("session token error " + Marshal.GetLastWin32Error()); return 4; }
        var si = new SI { desktop = "winsta0\\Winlogon" }; si.cb = Marshal.SizeOf(si); PI pi; string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
        if (!CreateProcessAsUserW(tok, exe, new StringBuilder("\"" + exe + "\" type"), IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, Dir, ref si, out pi)) { Log("start error " + Marshal.GetLastWin32Error()); return 5; }
        WaitForSingleObject(pi.p, 20000); CloseHandle(pi.p); CloseHandle(pi.t);
        bool ok = !Locked(ses); Log(ok ? "unlocked" : "still locked");
        return ok ? 0 : 6;
    }

    static string Desk() {
        IntPtr d = OpenInputDesktop(0, false, 0x10000000); if (d == IntPtr.Zero) return "?" + Marshal.GetLastWin32Error();
        var s = new StringBuilder(64); int n; GetUserObjectInformationW(d, 2, s, 128, out n); SetThreadDesktop(d); return s.ToString();
    }
    static bool Press(ushort vk, bool shift) {
        Func<ushort, uint, INPUT> k = (v, f) => new INPUT { type = 1, k = new KEY { vk = v, scan = (ushort)MapVirtualKey(v, 0), flags = f } };
        var a = shift ? new[] { k(0x10, 0), k(vk, 0), k(vk, 2), k(0x10, 2) } : new[] { k(vk, 0), k(vk, 2) };
        return SendInput((uint)a.Length, a, Marshal.SizeOf(typeof(INPUT))) == a.Length;
    }
    static int TypePin() {
        int ses = System.Diagnostics.Process.GetCurrentProcess().SessionId; string desk = Desk(); Log("lock screen desktop: " + desk);
        string pin = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(Dir, "pin.dat")), null, DataProtectionScope.LocalMachine));
        foreach (char c in pin) if (c < '0' || c > '9') { Log("only number PINs are supported"); return 1; }
        Press(0x11, false); Thread.Sleep(1500); desk = Desk();                  // Ctrl wakes the screen and lifts the picture
        if (desk != "Winlogon") { Press(0x11, false); Thread.Sleep(1500); desk = Desk(); }
        if (desk != "Winlogon" || !Locked(ses)) { Log("stopped before typing: desktop " + desk); return 2; }   // never type the PIN anywhere else
        for (int i = 0; i < 8; i++) Press(8, false);
        Thread.Sleep(150); bool sent = true;
        foreach (char c in pin) { if (Desk() != "Winlogon") break; sent &= Press(c, false); Thread.Sleep(70); }
        Log(sent ? "PIN typed" : "Windows refused the key presses");
        for (int i = 0; i < 12 && Locked(ses); i++) { Thread.Sleep(100); }
        if (Locked(ses) && Desk() == "Winlogon") { Press(0x0D, false); Log("Enter pressed"); }   // 4-digit PINs usually submit themselves
        for (int i = 0; i < 50 && Locked(ses); i++) Thread.Sleep(100);
        if (Locked(ses)) File.WriteAllText(FailFile, (Fails() + 1).ToString()); else File.Delete(FailFile);
        return 0;
    }
    static int Main(string[] a) {
        if (!System.Security.Principal.WindowsIdentity.GetCurrent().IsSystem) return 9;
        try { return a.Length > 0 && a[0] == "type" ? TypePin() : Run(); } catch (Exception e) { Log("error: " + e.Message); return 8; }
    }
}
