using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
// Offline speech: short phrases go to a local model on the CPU. Nothing is saved or sent anywhere.
public class Voice : IDisposable {
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string f, IntPtr h, uint flags);
    const string L = "transcribe"; const CallingConvention CC = CallingConvention.Cdecl;
    [DllImport(L, CallingConvention = CC)] static extern int transcribe_init_backends(byte[] dir);
    [DllImport(L, CallingConvention = CC)] static extern int transcribe_open(byte[] path, IntPtr load, IntPtr sess, out IntPtr s);
    [DllImport(L, CallingConvention = CC)] static extern void transcribe_close(IntPtr s);
    [DllImport(L, CallingConvention = CC)] static extern int transcribe_run(IntPtr s, float[] pcm, int n, IntPtr prm);
    [DllImport(L, CallingConvention = CC)] static extern IntPtr transcribe_full_text(IntPtr s);
    static bool ready; static readonly object gate = new object();
    public static string Dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine");
    public static int UnloadMs = 10000;                                         // free the memory after 10 quiet seconds; reloading is hidden by OnSpeech
    readonly Segmenter seg = new Segmenter(); readonly Queue<float[]> q = new Queue<float[]>(); readonly Thread th; volatile bool stop; bool busy, warm;
    public Action<string, float> OnCommand, OnUnsure; public Action<string> OnStatus, OnText;
    public bool Busy { get { return seg.InPhrase || !Idle; } }                 // still hearing or working out a phrase
    public bool Idle { get { lock (q) return q.Count == 0 && !busy; } }
    [DllImport(L, CallingConvention = CC)] static extern void transcribe_run_params_init(IntPtr p);
    volatile bool dictate; public Action<string, bool> OnDictation;   // text, and whether it began with the wake word
    public bool Dictate { get { return dictate; } set { dictate = value; seg.Long = value; } }
    static IntPtr primed;                                                       // automatic language, told to expect the name (offsets 72 and 80: vocabulary list and its length)
    static IntPtr Primed() {
        if (primed != IntPtr.Zero) return primed;
        var m = Marshal.AllocHGlobal(1024); Marshal.Copy(new byte[1024], 0, m, 1024); transcribe_run_params_init(m);
        var z = Z("Chanakya"); var w = Marshal.AllocHGlobal(z.Length); Marshal.Copy(z, 0, w, z.Length);
        var list = Marshal.AllocHGlobal(8); Marshal.WriteIntPtr(list, w); Marshal.WriteIntPtr(m, 72, list); Marshal.WriteInt32(m, 80, 1); return primed = m;
    }
    static IntPtr english;                                                      // engine options with language "en"
    static string Hear(IntPtr s, float[] p, bool en) {
        if (en && english == IntPtr.Zero) { var m = Marshal.AllocHGlobal(1024); Marshal.Copy(new byte[1024], 0, m, 1024); transcribe_run_params_init(m); var l = Marshal.AllocHGlobal(3); Marshal.Copy(Z("en"), 0, l, 3); Marshal.WriteIntPtr(m, 32, l); english = m; }
        if (transcribe_run(s, p, p.Length, en ? english : Primed()) != 0) return "";
        IntPtr tp = transcribe_full_text(s); int n = 0; while (Marshal.ReadByte(tp, n) != 0) n++;
        var b = new byte[n]; Marshal.Copy(tp, b, 0, n); string t = Encoding.UTF8.GetString(b); int cut = t.IndexOf("<|"); return (cut >= 0 ? t.Substring(0, cut) : t).Trim();
    }
    static byte[] Z(string s) { return Encoding.UTF8.GetBytes(s + "\0"); }
    public Voice() {
        seg.OnPhrase = p => { lock (q) { if (q.Count >= (dictate ? 12 : 3)) q.Dequeue(); q.Enqueue(p); Monitor.Pulse(q); } };
        seg.OnSpeech = () => { lock (q) { warm = true; Monitor.Pulse(q); } };   // load while they are still speaking
        th = new Thread(Loop) { IsBackground = true }; th.Start();
    }
    public void Feed(short[] s, int n) { seg.Feed(s, n); }
    static IntPtr Open() {
        lock (gate) if (!ready) {
            if (LoadLibraryEx(Path.Combine(Dir, "transcribe.dll"), IntPtr.Zero, 8) == IntPtr.Zero) throw new Exception("speech engine missing (" + Marshal.GetLastWin32Error() + ")");
            int r = transcribe_init_backends(Z(Dir)); if (r != 0) throw new Exception("engine start error " + r); ready = true;
        }
        IntPtr s; int e = transcribe_open(Z(Path.Combine(Dir, "model.gguf")), IntPtr.Zero, IntPtr.Zero, out s); if (e != 0) throw new Exception("model load error " + e); return s;
    }
    void Loop() {
        IntPtr s = IntPtr.Zero;
        try {
            while (!stop) {
                float[] p = null;
                lock (q) {
                    busy = false;
                    if (q.Count == 0 && !warm && !Monitor.Wait(q, UnloadMs) && s != IntPtr.Zero) { transcribe_close(s); s = IntPtr.Zero; }
                    if (q.Count > 0) { p = q.Dequeue(); busy = true; }
                    if (warm) { warm = false; busy = true; }
                    else if (p == null) continue;
                }
                if (s == IntPtr.Zero && !stop) s = Open();
                if (p == null || stop) continue;
                bool dict = dictate; string text = p.Length < 16000 * (dict ? 12 : 5) ? Hear(s, p, false) : "";
                if (OnText != null) OnText(text);
                double score; string rest, id = Matcher.Match(text, out score, out rest);
                if (dict && (id == null || score < Matcher.Enough)) { if (dictate && OnDictation != null) { text = id != null && rest == "" ? "" : Hear(s, p, true); if (text != "" || id != null) OnDictation(text, id != null); } continue; }
                if (id == null) continue;                                       // no wake word: forget it
                if (score >= Matcher.Enough) { if (OnCommand != null) OnCommand(id, (float)score); }
                else if (OnUnsure != null) OnUnsure("heard Chanakya + '" + rest + "'", (float)score);
            }
        } catch (Exception e) { if (OnStatus != null) OnStatus("voice stopped: " + e.Message); }
        if (s != IntPtr.Zero) transcribe_close(s);
    }
    public void Dispose() { stop = true; lock (q) Monitor.PulseAll(q); }
}
