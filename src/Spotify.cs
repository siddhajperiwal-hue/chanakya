using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
// "Play <song>": opens Spotify's own search and presses the play button of the best match through Windows accessibility.
static class Spotify {
    class Row { public string title, about; public AutomationElement play; }
    static IntPtr Window() { foreach (var p in Process.GetProcessesByName("Spotify")) if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle; return IntPtr.Zero; }
    static List<Row> Results(IntPtr win) {
        var l = new List<Row>(); if (win == IntPtr.Zero) return l;
        try {
            var type = AutomationElement.ControlTypeProperty;
            var grid = AutomationElement.FromHandle(win).FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(type, ControlType.DataGrid), new PropertyCondition(AutomationElement.NameProperty, "Search results")));
            if (grid == null) return l;
            var all = grid.FindAll(TreeScope.Descendants, new OrCondition(new PropertyCondition(type, ControlType.Button), new PropertyCondition(type, ControlType.Hyperlink), new PropertyCondition(type, ControlType.DataItem)));
            var pend = new List<string>(); Row cur = null;
            foreach (AutomationElement e in all) {
                string n = e.Current.Name ?? ""; var t = e.Current.ControlType;
                if (t == ControlType.Button && n == "Play" && l.Count == 0 && pend.Count > 0) { cur = new Row { title = pend[0], about = string.Join(" ", pend.ToArray()), play = e }; l.Add(cur); }   // top result
                else if (t == ControlType.Button && n.StartsWith("Play ") && n.Length > 5) { cur = new Row { title = n.Substring(5), about = "", play = e }; l.Add(cur); }
                else if (t == ControlType.Hyperlink && cur != null && l.Count > 1 && n != cur.title) cur.about += " " + n;
                else if (l.Count == 0 && n != "") pend.Add(n);
                if (l.Count > 12) break;
            }
        } catch (ElementNotAvailableException) { l.Clear(); }
        return l;
    }
    static string Sign(List<Row> l) { string s = ""; foreach (var r in l) s += r.title + "|"; return s; }
    static double Score(string q, Row r) {
        string artist = Regex.Match(r.about, "•\\s*(.+?)(\\s+More options|$)").Groups[1].Value; if (artist == "") artist = r.about.Trim();
        string z = Matcher.Sound(q), t = Matcher.Sound(r.title); if (z == t) return 1;
        return Math.Max(Matcher.Sim(z, t), Math.Max(Matcher.Sim(z, Matcher.Sound(r.title + artist)), Math.Max(Matcher.Sim(z, Matcher.Sound(r.title + "by" + artist)), Matcher.Sim(z, Matcher.Sound(artist + r.title)))));
    }
    public static string Play(string song) {
        song = Regex.Replace(song.Trim(), @"(\s+(on|in|from)\s+spotify|\s+please|\s+song)+$", "", RegexOptions.IgnoreCase); song = Regex.Replace(song, @"^(the\s+song|song|a\s+song\s+called)\s+", "", RegexOptions.IgnoreCase).Trim();
        if (song == "") return "I did not catch the song name";
        string old = Sign(Results(Window())), before = Commands.NowPlaying(true);
        Process.Start(new ProcessStartInfo("spotify:search:" + Uri.EscapeDataString(Regex.Replace(song, @"\bby\b", "", RegexOptions.IgnoreCase))) { UseShellExecute = true });
        var w = Stopwatch.StartNew(); List<Row> l; 
        while (true) {                                                          // wait for new results, not the previous search's
            Thread.Sleep(250); l = Results(Window());
            if (l.Count > 1 && (Sign(l) != old || w.ElapsedMilliseconds > 3000)) { string a = Sign(l); Thread.Sleep(250); l = Results(Window()); if (l.Count > 1 && Sign(l) == a) break; }
            if (w.ElapsedMilliseconds > 25000) return "could not find " + song + " on Spotify";
        }
        var best = l[0]; double top = Score(song, l[0]) + 0.05;                  // Spotify's own first choice, unless another row fits clearly better
        foreach (var r in l) { double s = Score(song, r); if (s >= 0.75 && s > top) { top = s; best = r; } }
        ((InvokePattern)best.play.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        for (int i = 0; i < 20; i++) { Thread.Sleep(200); string now = Commands.NowPlaying(true); if (now != "" && now != before && Commands.MediaPlaying()) return "playing " + now; }
        return "playing " + best.title;
    }
}
