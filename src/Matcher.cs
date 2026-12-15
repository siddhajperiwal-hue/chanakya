using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
// Turns a transcript (English or Hindi script) into a command, only if the whole phrase is "Chanakya <command>".
public static class Matcher {
    static readonly string[][] Cmds = {
        new[] { "sleep", "light sleep", "lait slip" }, new[] { "next", "next song", "nekst song", "nek song", "nekst sang", "play next song", "ple nekst song" },
        new[] { "chrome", "open chrome", "opan krom" }, new[] { "lock", "lock" }, new[] { "unlock", "unlock", "anlok", "on lock", "and lock" }, new[] { "control", "take control", "tek kantrol", "tek kontrol" }, new[] { "stop", "stop", "stap", "stok" }, new[] { "close", "close", "kloj", "klos", "clothes" }, new[] { "cancel", "cancel", "kainsal" }, new[] { "mute", "mute", "myut" }, new[] { "unmute", "unmute", "anmyut", "on mute" },
        new[] { "clear", "clear", "kliyar", "klir" }, new[] { "clear all", "clear all", "clear ol", "kliyar al", "kliyar ol", "klir al", "klir ol" },
        new[] { "music", "music", "myujik", "play music", "ple myujik", "play spotify" },
        new[] { "pause", "pause", "pause music", "pause the music", "pause song", "poj", "poj myujik", "pos myujik", "poj song" },
        new[] { "previous", "previous song", "previous", "privias song", "privias sang", "priviyas song", "last song", "play previous song", "ple privias song" }, new[] { "claude", "claude", "cloud", "klod", "klord", "klor", "klaud", "flor" },
        new[] { "codex", "gpt", "jipiti", "chat gpt", "chait jipiti", "chet jipiti", "codex", "kodek", "kode x" } };
    static readonly string[] VolWords = { "volume", "volyum", "valyum", "bolivud" };
    static readonly List<KeyValuePair<string, int>> Nums = new List<KeyValuePair<string, int>>();
    static Matcher() {
        string[] u1 = "zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen".Split(' ');
        string[] u2 = "jiro van tu tri for faiv siks sevan et nain ten ilevan tvelv tartin fortin fiftin sikstin sevantin etin naintin".Split(' ');
        string[] t1 = "x x twenty thirty forty fifty sixty seventy eighty ninety".Split(' '), t2 = "x x tventi tarti forti fifti siksti sevanti eti nainti".Split(' ');
        foreach (var f in new[] { new[] { u1, t1 }, new[] { u2, t2 } }) for (int n = 0; n < 100; n++) Nums.Add(new KeyValuePair<string, int>(Sound(n < 20 ? f[0][n] : f[1][n / 10] + (n % 10 == 0 ? "" : f[0][n % 10])), n));
        foreach (var h in new[] { "hundred", "one hundred", "handred", "van handred", "full", "ful" }) Nums.Add(new KeyValuePair<string, int>(Sound(h), 100));
    }
    // Hindi script to rough Latin spelling.
    public static string Latin(string s) {
        const string cons = "k kh g gh n ch chh j jh n t th d dh n t th d dh n n p ph b bh m y r r l l l v sh sh s h";
        var c = cons.Split(' '); var o = new StringBuilder(); bool inherent = false;
        s = s.Normalize(NormalizationForm.FormD);
        foreach (char ch in s) {
            int x = ch - 0x900;
            if (x < 0 || x > 0x7F) { inherent = false; o.Append(ch); continue; }
            if (x >= 0x15 && x <= 0x39) { if (inherent) o.Append('a'); o.Append(c[x - 0x15]); inherent = true; continue; }
            if (x == 0x4D) { inherent = false; continue; }
            if (x == 0x3C) continue;
            if (x >= 0x66 && x <= 0x6F) { o.Append((char)('0' + x - 0x66)); inherent = false; continue; }
            if (x >= 1 && x <= 3) { if (inherent) o.Append('a'); inherent = false; if (x < 3) o.Append('n'); continue; }
            string v = x == 0x3E || x == 5 || x == 6 ? "a" : x == 0x3F || x == 0x40 || x == 7 || x == 8 ? "i" : x == 0x41 || x == 0x42 || x == 9 || x == 10 ? "u"
                : (x >= 0x45 && x <= 0x47) || (x >= 0x0D && x <= 0x0F) ? "e" : x == 0x48 || x == 0x10 ? "ai" : (x >= 0x49 && x <= 0x4B) || (x >= 0x11 && x <= 0x13) ? "o" : x == 0x4C || x == 0x14 ? "au" : "";
            o.Append(v); if (v != "") inherent = false;
        }
        return o.ToString();
    }
    // Collapses spelling differences: "Chrome"/"krom", "music"/"myujik".
    public static string Sound(string s) {
        s = Regex.Replace(Latin(s).ToLowerInvariant(), "[^a-z0-9]", "");
        s = s.Replace("chh", "ch").Replace("sh", "s").Replace("ch", "C").Replace("ph", "f").Replace("th", "t").Replace("dh", "d").Replace("kh", "k").Replace("gh", "").Replace("bh", "b").Replace("jh", "j");
        s = s.Replace("ck", "k").Replace("x", "ks").Replace("c", "k").Replace("q", "k").Replace("w", "v").Replace("z", "j").Replace("ee", "i").Replace("oo", "u").Replace("y", "i");
        s = Regex.Replace(s, "([A-Za-z])\\1+", "$1"); return s.Replace("Crom", "krom");
    }
    public static double Sim(string a, string b) {
        var p = new int[b.Length + 1]; for (int j = 0; j <= b.Length; j++) p[j] = j;
        for (int i = 1; i <= a.Length; i++) { int d = p[0]; p[0] = i; for (int j = 1; j <= b.Length; j++) { int t = p[j]; p[j] = Math.Min(Math.Min(p[j] + 1, p[j - 1] + 1), d + (a[i - 1] == b[j - 1] ? 0 : 1)); d = t; } }
        double r = 1 - (double)p[b.Length] / Math.Max(1, Math.Max(a.Length, b.Length));
        return Math.Min(a.Length, b.Length) <= 4 && r < 1 ? 0 : r;               // short words must match exactly
    }
    static string Best(string z, out double score) {
        string id = null; score = 0;
        foreach (var c in Cmds) for (int i = 1; i < c.Length; i++) { double s = Sim(z, Sound(c[i])); if (s > score) { score = s; id = c[0]; } }
        foreach (var vw in VolWords) {
            string v = Sound(vw); if (!z.StartsWith(v)) continue;
            string r = Regex.Replace(z.Substring(v.Length), "(persent|pers[ae]nt|perkent)$", ""); int n;
            if (int.TryParse(r, out n)) { if (n <= 100) { score = 1; return "volume " + n; } continue; }
            double b1 = 0, b2 = 0; int bn = -1;
            foreach (var k in Nums) { double s = r == k.Key ? 1 : Sim(r, k.Key); if (s > b1) { if (k.Value != bn) b2 = b1; b1 = s; bn = k.Value; } else if (k.Value != bn && s > b2) b2 = s; }
            if (b1 > score && b1 - b2 > 0.05) { score = b1; id = "volume " + bn; }
        }
        return id;
    }
    const string Wake1 = "^(C|k|j|s)h?[aeiou]+[nrl]+[aeiou]*[bdgmnpt]?[aeiou]*k[aeiou]+", Wake2 = "^C[aeiou]+n[aeiou]+(l[aeiou]*|[aeiou])";
    static readonly string[] Play = { "plai", "plais", "plaid", "ple", "plei" }, Close = { "klose", "klos", "kloj", "kloje", "klosd", "klosed", "klotes" }, OpenWords = { "open", "opan", "opens", "opened", "oupen" };
    static string VerbOf(string word) { string z = Sound(word); return Array.IndexOf(Play, z) >= 0 ? "play" : Array.IndexOf(Close, z) >= 0 ? "close" : Array.IndexOf(OpenWords, z) >= 0 ? "open" : null; }
    // "Chanakya play <song>" / "Chanakya close <app>" / "Chanakya open <app>": returns the verb and the free text after it, or null.
    // needWake is false for a second, English hearing of the same phrase, where the name often comes out wrong.
    public static string Open(string text, bool needWake, out string arg) {
        arg = ""; int cut = text.IndexOf("<|"); if (cut >= 0) text = text.Substring(0, cut);
        var w = text.Split(new[] { ' ', ',', '.', '!', '?', '\u0964' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = needWake ? 1 : 0; i < w.Length - 1 && i < 6; i++) {
            string v = VerbOf(w[i]); if (v == null) continue;
            string name = Sound(string.Join("", w, 0, i)); if (needWake && !Regex.IsMatch(name, Wake1 + "m?$") && !Regex.IsMatch(name, Wake2 + "$")) return null;
            arg = string.Join(" ", w, i + 1, w.Length - i - 1); return v;
        }
        return null;
    }
    public const double Enough = 0.7;
    // Returns null if the wake word was not said. Otherwise the best command, its score, and what followed the wake word.
    public static string Match(string text, out double score, out string rest) {
        score = 0; rest = null; string best = null; int cut = text.IndexOf("<|"); if (cut >= 0) text = text.Substring(0, cut);
        string z = Sound(text);
        // Usual forms: Canakia, jankia, kanake, Calokia, Canatke. Without a "k" sound only longer "Ch..." forms count (Canelia, Cania, Canel), so "chal" or "China" do not.
        var m = Regex.Match(z, Wake1); int min = 3;
        if (!m.Success) { m = Regex.Match(z, Wake2); min = 5; if (!m.Success || m.Length < min) return null; }
        for (int e = m.Length; e >= min; e--) foreach (int skip in new[] { 0, 1 }) {
            if (skip == 1 && !(e < z.Length && z[e] == 'm')) continue;            // "Chanakyam music"
            string r = z.Substring(e + skip); double s; string id = Best(r, out s);
            foreach (var c in Cmds) for (int k = 1; k < c.Length; k++) { string w = Sound(c[k]); if (w.Length >= 8 && s < 0.8 && r.StartsWith(w)) { s = 0.8; id = c[0]; } }   // clear command, then noise
            if (id != null && s > score) { score = s; best = id; }
            if ("aeiou".IndexOf(z[e - 1]) < 0) break;
        }
        rest = z.Substring(m.Length); if (min == 5 && score < 0.8) return null; return best ?? "?";
    }
}
