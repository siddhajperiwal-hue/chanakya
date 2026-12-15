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
    static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew(); long named0 = -100000;   // when the name was last said on its own
    public static int UnloadMs = 10000;                                         // free the memory after 10 quiet seconds; reloading is hidden by OnSpeech
    readonly Segmenter seg = new Segmenter(); struct Phrase { public float[] pcm; public double level; } readonly Queue<Phrase> q = new Queue<Phrase>(); readonly Thread th; volatile bool stop; bool busy, warm;
    public Action<string, float> OnCommand, OnUnsure; public Action<string> OnStatus, OnText;
    public bool Busy { get { return seg.InPhrase || !Idle; } }                 // still hearing or working out a phrase
    public bool Idle { get { lock (q) return q.Count == 0 && !busy; } }
    [DllImport(L, CallingConvention = CC)] static extern void transcribe_run_params_init(IntPtr p);
    // Background filter while dictating. "user" is how loud the person who said "take control" is.
    public static double GateAt = 0.25, KeepAt = 0.4; double lastCommand, user; public Action<string> OnNote = x => { };
    void Follow(double level) { user = user * 0.8 + level * 0.2; SetGate(); }
    // While music plays the filter is stricter, so that it neither types lyrics nor waits for the song to pause.
    public static double MusicGateAt = 0.45, MusicKeepAt = 0.6; public Func<bool> Playing = () => false; volatile bool music;
    public bool Music { get { return music; } set { music = value; SetGate(); } }
    void SetGate() { seg.Hold = music ? 0.85f : 0.5f; seg.Gate = (float)(user * (music ? MusicGateAt : GateAt)); }
    static readonly System.Text.RegularExpressions.Regex Short = new System.Text.RegularExpressions.Regex(@"^\W*(send\W+)?(go|stop|close|clear|cancel|(un)?mute)\W*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase), Letters = new System.Text.RegularExpressions.Regex(@"[A-Za-z\u0900-\u097F]");
    volatile bool dictate; public Action<string, bool> OnDictation;   // text, and whether it began with the wake word
    public bool Dictate { get { return dictate; } set {
            user = value ? lastCommand : 0; SetGate(); seg.Long = value; bool was = dictate; dictate = value;
            if (value && !was) new Thread(() => { while (dictate) { Music = Playing(); Thread.Sleep(2000); } Music = false; }) { IsBackground = true }.Start();
        } }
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
        seg.OnPhrase = (pcm, lv) => { var p = new Phrase { pcm = pcm, level = lv }; lock (q) { if (q.Count >= (dictate ? 12 : 3)) q.Dequeue(); q.Enqueue(p); Monitor.Pulse(q); } };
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
                float[] p = null; double level = 0;
                lock (q) {
                    busy = false;
                    if (q.Count == 0 && !warm && !Monitor.Wait(q, UnloadMs) && s != IntPtr.Zero) { transcribe_close(s); s = IntPtr.Zero; }
                    if (q.Count > 0) { var ph = q.Dequeue(); p = ph.pcm; level = ph.level; busy = true; }
                    if (warm) { warm = false; busy = true; }
                    else if (p == null) continue;
                }
                if (s == IntPtr.Zero && !stop) s = Open();
                if (p == null || stop) continue;
                bool dict = dictate; string text = p.Length < 16000 * (dict ? 12 : 5) ? Hear(s, p, false) : "";
                if (OnText != null) OnText(text);
                double score; string rest, id = Matcher.Match(text, out score, out rest);
                // "Chanakya" ... pause ... "next song": the name alone counts for the phrase that follows it.
                long began = clock.ElapsedMilliseconds - p.Length / 16;
                if (id == null && text != "" && began - named0 < 2500) {
                    string joined = "Chanakya " + text, r2, a2; double s2; string id2 = Matcher.Match(joined, out s2, out r2);
                    if (s2 >= Matcher.Enough || Matcher.Open(joined, true, out a2) != null) { text = joined; id = id2; score = s2; rest = r2; }
                }
                named0 = id != null && rest == "" && score < Matcher.Enough ? clock.ElapsedMilliseconds : -100000;
                string arg; string verb = score < 0.85 ? Matcher.Open(text, true, out arg) : null;
                if (verb != null) {                                             // free text: hear it again in English for better names
                    string arg2; Matcher.Open(text, true, out arg); string en = Hear(s, p, true); if (Matcher.Open(en, false, out arg2) == verb && arg2 != "") arg = arg2;
                    id = verb + ":" + arg; score = 1;
                }
                if (id != null && score >= Matcher.Enough) { lastCommand = level; if (dict) user = level; }
                if (dict && (id == null || score < Matcher.Enough)) {
                    if (!dictate || OnDictation == null) continue;
                    double share = user > 0 ? level / user : 1; bool named = id != null;
                    if (!named && p.Length < 16000 * 12 && !Letters.IsMatch(text)) { OnNote("  background sound ignored"); continue; }   // noise comes out empty or in another script
                    text = named && rest == "" ? "" : Hear(s, p, true);
                    if (!named && share < (music ? MusicKeepAt : KeepAt) && !Short.IsMatch(text)) { OnNote("  quieter voice ignored (" + share.ToString("F2") + " of yours)"); continue; }
                    if (named || share >= (music ? MusicKeepAt : KeepAt)) Follow(level);
                    if (text != "" || named) OnDictation(text, named); continue;
                }
                if (id == null) continue;                                       // no wake word: forget it
                if (score >= Matcher.Enough) { if (OnCommand != null) OnCommand(id, (float)score); }
                else if (OnUnsure != null) OnUnsure("heard Chanakya + '" + rest + "'", (float)score);
            }
        } catch (Exception e) { if (OnStatus != null) OnStatus("voice stopped: " + e.Message); }
        if (s != IntPtr.Zero) transcribe_close(s);
    }
    public void Dispose() { stop = true; lock (q) Monitor.PulseAll(q); }
}
