using System;
using System.Collections.Generic;
// Cuts live mic audio into short phrases, ignoring steady background sound. Audio stays in memory.
public class Segmenter {
    const int N = 512, H = 256, Pre = 22, Hang = 32;    // 16 ms steps: 350 ms lead-in, 510 ms of quiet ends a phrase
    public static double OpenAt = 1.8, EndAt = 0.2;   // EndAt: a phrase is over when the sound falls below this share of its loudest part
    public volatile bool Long;   // Long: dictation, so allow long sentences and a short "go"
    public volatile float Gate, Hold = 0.5f;         // while dictating: sound below this level is background, not the user
    public Action<float[], double> OnPhrase;   // audio and how loud its louder parts are
    public Action OnSpeech;   // OnSpeech: someone has started talking
    readonly double[] re = new double[N], im = new double[N], win = new double[N], hist = new double[320];
    readonly float[] inb = new float[N]; readonly Queue<float[]> pre = new Queue<float[]>(); List<float> cur;
    double floor = 1, sm; int fill, quiet, loud; long fr; double peak; readonly List<double> lev = new List<double>();   // lev: loudness of each step in cur
    public bool InPhrase { get { return cur != null; } }
    public Segmenter() { for (int i = 0; i < N; i++) win[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N); }
    public void Feed(short[] s, int n) {
        for (int i = 0; i < n; i++) { inb[N - H + fill] = s[i] / 32768f; if (++fill == H) { fill = 0; Step(); Array.Copy(inb, H, inb, 0, N - H); } }
    }
    void Step() {
        for (int i = 0; i < N; i++) { re[i] = inb[i] * win[i]; im[i] = 0; }
        Fft(re, im);
        double band = 0; for (int k = 10; k <= 110; k++) band += re[k] * re[k] + im[k] * im[k];      // 300-3400 Hz
        double lv = Math.Sqrt(band); sm = fr == 0 ? lv : 0.6 * sm + 0.4 * lv;
        hist[fr % hist.Length] = lv; int have = (int)Math.Min(fr + 1, hist.Length);
        if (fr < 60 || fr % 8 == 0) { var t = new double[have]; Array.Copy(hist, t, have); Array.Sort(t); floor = Math.Max(t[(int)(have * 0.35)], 0.02); }
        fr++;
        var b = new float[H]; Array.Copy(inb, N - H, b, 0, H);
        bool voice = fr > 30 && sm > floor * OpenAt && sm > (cur == null ? Gate : Gate * Hold) && (cur == null || sm > peak * EndAt);
        if (cur == null) {
            pre.Enqueue(b); if (pre.Count > Pre) pre.Dequeue();
            if (voice) { cur = new List<float>(); foreach (var p in pre) cur.AddRange(p); pre.Clear(); quiet = 0; loud = 1; peak = sm; lev.Clear(); for (int i = 0; i < cur.Count / H; i++) lev.Add(sm); }
            return;
        }
        cur.AddRange(b); lev.Add(sm); peak = Math.Max(peak * 0.998, sm);
        if (voice) { quiet = 0; if (++loud == 12 && OnSpeech != null) OnSpeech(); } else quiet++;
        if (cur.Count > 16000 * (Long ? 25 : 5)) { Split(); return; }
        if (quiet < (Long ? 22 : Hang)) return;
        if (loud >= (Long ? 6 : 22) && OnPhrase != null) OnPhrase(cur.ToArray(), Level(lev.Count)); // under 350 ms of sound is a click or clap
        cur = null;
    }
    // Constant sound with no pause: cut at the quietest moment and carry on, so a command inside it is never lost.
    void Split() {
        int best = lev.Count / 2; double low = double.MaxValue;
        for (int i = 60; i < lev.Count - 12; i++) { double v = 0; for (int k = -5; k <= 5; k++) v += lev[i + k]; if (v < low) { low = v; best = i; } }
        if (loud >= 22 && OnPhrase != null) OnPhrase(cur.GetRange(0, best * H).ToArray(), Level(best));
        cur.RemoveRange(0, best * H); lev.RemoveRange(0, best); peak = 0; foreach (double v in lev) peak = Math.Max(peak, v);
        loud = 0; foreach (double v in lev) if (v > floor * OpenAt && v > peak * EndAt) loud++; quiet = 0;
    }
    double Level(int n) { if (n == 0) return 0; var a = lev.GetRange(0, n); a.Sort(); return a[(int)(n * 0.85)]; }
    static void Fft(double[] r, double[] m) {
        int n = r.Length;
        for (int i = 1, j = 0; i < n; i++) { int b = n >> 1; for (; (j & b) != 0; b >>= 1) j ^= b; j ^= b; if (i < j) { double t = r[i]; r[i] = r[j]; r[j] = t; } }
        for (int len = 2; len <= n; len <<= 1) {
            double a = -2 * Math.PI / len, wr = Math.Cos(a), wi = Math.Sin(a);
            for (int i = 0; i < n; i += len) { double cr = 1, ci = 0; for (int k = 0; k < len / 2; k++) { int p = i + k, q = p + len / 2; double tr = r[q] * cr - m[q] * ci, ti = r[q] * ci + m[q] * cr; r[q] = r[p] - tr; m[q] = m[p] - ti; r[p] += tr; m[p] += ti; double nr = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = nr; } }
        }
    }
}
