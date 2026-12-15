using System;
// Finds two short, sharp sounds close together. Works on 16 kHz mono samples; stores no audio.
public class ClapDetector {
    const int Hop = 80;               // 5 ms
    public double MinLevel = 0.02;    // quietest clap accepted (sensitivity)
    public double Ratio = 4; public const double SleepFactor = 3;          // how far above background noise
    public double Peak;               // loudest recent level, for diagnostics
    public int SingleClaps;
    double prev, sum, floor = 0.002; int n; long t;
    double[] hist = new double[4];
    long onset = -1; double onsetPeak, tail; int tailN;
    int count; long firstT, lastT, blockedUntil; double firstPeak; string levels = "";
    int needed = 2;                   // claps wanted: 2, 3, or 0 = report whatever was heard
    public int Needed { get { return needed; } set { if (needed != value) { needed = value; resetAsked = true; } } }
    volatile bool resetAsked;
    public string Levels = ""; public int SequenceMs; public double Quietest, Loudest; double quietest, loudest; public const double LoudestFactor = 5.5;   // speech reaches about 0.10, real claps 0.13 and up

    // Returns the number of claps in a finished pattern, else 0.
    public int Feed(short[] s, int len) {
        int hit = 0; if (resetAsked) { resetAsked = false; Reset(); }
        for (int i = 0; i < len; i++) {
            double x = s[i] / 32768.0, y = x - prev; prev = x;
            sum += y * y;
            if (++n == Hop) { double e = Math.Sqrt(sum / Hop); n = 0; sum = 0; int r = Frame(e); if (r > 0) hit = r; }
        }
        return hit;
    }
    void Reset() { count = 0; levels = ""; }
    public Action<string> OnMiss;     // told why a started pattern was dropped
    double[] trace = new double[600];   // last 3 s of loudness numbers (not audio), for diagnosing misses
    string Trace() { var b = new System.Text.StringBuilder(); for (long i = Math.Max(1, t - 599); i <= t; i++) b.Append((int)(trace[i % 600] * 1000)).Append(i == t ? "" : ","); return b.ToString(); }
    public string LastTrace = "";
    void Miss(string why) { if (count >= 2 && OnMiss != null) { LastTrace = "floor " + floor.ToString("F4") + " levels/1000 per 5ms: " + Trace(); } if (count >= 2 && OnMiss != null) OnMiss(count + " claps then dropped (" + why + "), levels " + levels); Reset(); }
    int Done() { int c = count; Levels = levels; Quietest = quietest; Loudest = loudest; SequenceMs = (int)(t - firstT) * 5; Reset(); return c; }
    int Frame(double e) {
        t++;
        if (e > Peak) Peak = e;
        double before = hist[t % 4];              // level 20 ms ago
        hist[t % 4] = e; trace[t % 600] = e;
        double min = needed == 3 ? MinLevel * SleepFactor : MinLevel;   // screen on: ignore anything quieter than a real clap
        if (needed == 3 && count > 0) min = Math.Max(min, firstPeak * 0.45);      // ignore beats weaker than the first clap
        bool loud = e > Math.Max(min, floor * Ratio);
        if (onset < 0) {
            floor += (e < floor ? 0.05 : 0.004) * (Math.Min(e, floor * 4) - floor);
            if (floor < 0.0003) floor = 0.0003;
            if (loud && t > 40) {
                if (e > before * 3) { onset = t; onsetPeak = e; tail = 0; tailN = 0; }
                else if (needed != 3) Miss("sound not sudden, " + e.ToString("F3"));   // loud but not sudden: speech, music
            }
        } else {
            long age = t - onset;
            if (age <= 5) onsetPeak = Math.Max(onsetPeak, e);
            else if (age > 16) { tail += e; tailN++; }
            if (age >= 22) {                      // 80-110 ms later it must have died away
                bool clap = tail / tailN < onsetPeak * 0.25;
                long at = onset; onset = -1;
                if (!clap) Miss("sound too long, " + onsetPeak.ToString("F3")); else { SingleClaps++; Clap(at); }
            }
        }
        if (count > 0 && onset < 0) {
            long quiet = t - lastT;
            if (needed > 0 && count == needed && quiet > 70) return Done();   // 350 ms with no extra clap
            if (quiet > 190) { if (needed == 0 && count > 1) return Done(); Miss("no more claps"); }
        }
        return 0;
    }
    void Clap(long at) {
        if (at < blockedUntil) { blockedUntil = at + 190; return; }           // still in applause
        long gap = at - lastT; double even = count == 2 ? (double)gap / (lastT - firstT) : 1; double r = onsetPeak / Math.Max(firstPeak, 1e-9);
        if (count > 0 && (gap < 30 || gap > 160 || r < (needed == 3 ? 0.4 : 0.2) || r > (needed == 3 ? 2.5 : 5) || even < 0.6 || even > 1.67)) Miss("uneven: gap " + gap * 5 + " ms, " + onsetPeak.ToString("F3"));
        if (count == 0) { firstT = at; firstPeak = quietest = loudest = onsetPeak; }
        quietest = Math.Min(quietest, onsetPeak); loudest = Math.Max(loudest, onsetPeak);
        count++; lastT = at; levels += onsetPeak.ToString("F3") + " ";
        if (count > (needed == 0 ? 3 : needed)) { Miss("too many claps"); blockedUntil = at + 190; }
    }
}
// Holds a triple clap back until we know it was not speech: "Chanakya take control" has three sharp sounds too.
public class ClapGate {
    public const int Before = 2500, MinWait = 600, MaxWait = 3000;              // milliseconds
    long speech = long.MinValue / 2, claps = -1;
    public bool Waiting { get { return claps >= 0; } }
    public bool Claps(long now) { if (now - speech < Before) return false; claps = now; return true; }   // false: speech was just heard
    public bool Speech(long now) { speech = now; bool was = Waiting; claps = -1; return was; }            // true: cancelled a pending one
    public bool Ready(long now, bool voiceBusy) {
        if (!Waiting || now - claps < MinWait || (voiceBusy && now - claps < MaxWait)) return false;
        claps = -1; return true;
    }
}
