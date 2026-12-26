using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class Native
{
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, int f);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref Point p);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] public static extern int SetWindowTheme(IntPtr h, string app, string id);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] public static extern int GetDpiForWindow(IntPtr h);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int n);
    public struct RECT { public int L, T, R, B; }
}

// One finished match as the replay reports it.
class Final { public string File; public DateTime From, To; public List<string[]> Rows = new List<string[]>(); }

// Waits for Fortnite, watches its window while it is open, and checks results against the replays.
class Engine
{
    public string Process0 = "FortniteClient-Win64-Shipping";
    public readonly string Program, Data; // where the program is, and where your history and settings are
    public Engine(string program, string data) { Program = program; Data = data; Directory.CreateDirectory(data); }

    // Raised on background threads.
    public Action<bool> GameChanged = delegate { }; public Action Changed = delegate { };
    public Action<Event, Rectangle> Label = delegate { };
    public Action<List<string>> Solved = delegate { }; // people who were "not sure" until the replay settled it
    public string Demos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteGame", "Saved", "Demos");
    public volatile bool Checking; // the round is over and its replay is being read
    public readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Before = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(); // replay row -> what the screen said

    public volatile string Status = "Waiting for Fortnite to start", Screen = "", Problem = "", Checked = "";
    public volatile bool Running;
    public Rectangle GameArea; // where the game was last seen
    readonly object gate = new object(); Tracker tracker; volatile bool closing; DateTime namesStamp;
    public volatile int[] Totals = new int[3]; // bots killed, humans killed, killed by humans
    List<Final> finals = new List<Final>(); DateTime gameEnded = DateTime.MinValue;

    public void Start() { Go(GameLoop); Go(ScreenLoop); Go(ReplayLoop); }
    public void Stop() { closing = true; }
    static void Go(ThreadStart run) { new Thread(run) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start(); }
    public List<Event> Live() { lock (gate) return tracker == null ? new List<Event>() : tracker.Visible(); }
    public List<Final> Finals() { return finals; }

    // Only looks at the list of running programs. Nothing is opened, read or changed in the game.
    volatile int[] pids = new int[0];
    void GameLoop()
    {
        while (!closing)
        {
            var list = Process.GetProcessesByName(Process0); pids = list.Select(p => p.Id).ToArray(); foreach (var p in list) p.Dispose();
            bool on = pids.Length > 0;
            if (on != Running) { Running = on; if (!on) { gameEnded = DateTime.Now; Status = "Waiting for Fortnite to start"; Problem = ""; } GameChanged(on); Changed(); }
            Thread.Sleep(on ? 3000 : 2000);
        }
    }

    // Finds the game window on whichever monitor it is, and whether it can be seen.
    IntPtr window;
    Rectangle Find(out string why)
    {
        why = "Fortnite is starting"; var ids = pids;
        if (window == IntPtr.Zero || !Ours(window, ids))
        {
            window = IntPtr.Zero;
            Native.EnumWindows((h, l) => { if (Ours(h, ids)) { window = h; return false; } return true; }, IntPtr.Zero);
        }
        if (window == IntPtr.Zero) return Rectangle.Empty;
        Native.RECT r; var p = Point.Empty;
        why = "Fortnite is minimised";
        if (Native.IsIconic(window) || !Native.GetClientRect(window, out r) || r.R < 640 || !Native.ClientToScreen(window, ref p)) return Rectangle.Empty;
        var win = new Rectangle(p.X, p.Y, r.R, r.B); GameArea = win;
        // Something else on top (a video, another program) must never be read as the game.
        why = "Fortnite is behind another window";
        foreach (var y in new[] { 0.7, 0.85 })
        {
            var over = Native.GetAncestor(Native.WindowFromPoint(new Point(win.Left + win.Width / 2, win.Top + (int)(win.Height * y))), 2);
            if (over == window) continue;
            int pid; Native.GetWindowThreadProcessId(over, out pid);
            try { using (var q = Process.GetProcessById(pid)) why = "Fortnite is behind " + q.ProcessName; } catch (ArgumentException) { }
            return Rectangle.Empty;
        }
        return win;
    }

    static bool Ours(IntPtr h, int[] ids)
    {
        int pid; Native.GetWindowThreadProcessId(h, out pid); if (!ids.Contains(pid) || !Native.IsWindowVisible(h)) return false;
        var sb = new StringBuilder(64); Native.GetWindowText(h, sb, 64); return sb.ToString().Trim() == "Fortnite";
    }

    void ScreenLoop()
    {
        ScreenReader reader;
        try { reader = new ScreenReader(); if (!reader.Ready) throw new Exception("no text recognition language is installed"); }
        catch (Exception e) { Problem = "Windows can't read text on this PC: " + e.Message; Changed(); return; }
        string last = ""; Event shown = null; DateTime firstSeen = DateTime.MinValue, busy = DateTime.MinValue; int black = 0;
        while (!closing)
        {
            if (!Running || tracker == null) { if (hdr != null) CloseHdr(); described = Rectangle.Empty; last = ""; Thread.Sleep(300); continue; }
            var watch = Stopwatch.StartNew(); string now;
            try
            {
                var win = Find(out now);
                if (!win.IsEmpty)
                {
                    now = "Watching Fortnite";
                    Aim(win); Describe(win);
                    bool dark; var seen = Look(reader, win, out dark); var at = DateTime.Now;
                    black = dark ? black + 1 : 0;
                    Problem = black > 40 ? "The game picture is black. In Fortnite's video settings, choose Windowed Fullscreen." : hdrFail.Length > 0 ? hdrFail : Math.Min(win.Width / 1920.0, win.Height / 1080.0) < 0.9 ? "Fortnite is running below 1080p, so some small names may be missed." : "";
                    if ((at - lastShot).TotalSeconds >= 1) { lastShot = at; KeepShot(win, at); }
                    List<Event> changed; Event current = null;
                    lock (gate) { changed = tracker.Feed(seen, at); if (seen.Count > 0) current = tracker.Events.LastOrDefault(e => e.LastSeen == at); }
                    if (changed.Count > 0) Changed();
                    if (current != null && (current.Titled || current.Verdict == Verdict.Bot))
                    {
                        busy = at; if (current != shown) { shown = current; firstSeen = at; }
                        // Say nothing for the first moment rather than flashing "not sure".
                        if (current.Settled || (at - firstSeen).TotalSeconds > 1.2) Label(current, win);
                    }
                }
            }
            catch (Exception e) { CloseHdr(); now = "Can't read the screen right now"; Problem = e.GetBaseException().Message; }
            if (Running && now != last) { last = now; Status = now; Changed(); }
            // Read faster while a kill is on screen, so the label follows it.
            Thread.Sleep((int)Math.Max((DateTime.Now - busy).TotalSeconds < 1.5 ? 25 : 60, ((DateTime.Now - busy).TotalSeconds < 1.5 ? 80 : 250) - watch.ElapsedMilliseconds));
        }
        CloseHdr();
    }

    // Small pictures of the match, kept only until it has been scored. Moments the tracker got wrong go to live\missed.
    static readonly string shots = Path.Combine(Path.GetTempPath(), "FortniteBotTracker");
    DateTime lastShot, pruned;

    void KeepShot(Rectangle win, DateTime at)
    {
        try
        {
            Directory.CreateDirectory(shots);
            using (var bmp = Grab(win, 1280.0 / win.Width)) using (var rgb = bmp.Clone(new Rectangle(Point.Empty, bmp.Size), PixelFormat.Format24bppRgb)) rgb.Save(Path.Combine(shots, at.ToString("yyyyMMdd-HHmmss") + ".jpg"), ImageFormat.Jpeg);
            if ((at - pruned).TotalMinutes > 1) { pruned = at; ClearShots(at.AddMinutes(-40)); }
        }
        catch (Exception) { }
    }

    public static void ClearShots(DateTime before)
    {
        if (!Directory.Exists(shots)) return;
        foreach (var f in Directory.GetFiles(shots, "*.jpg")) if (File.GetLastWriteTime(f) < before) try { File.Delete(f); } catch (IOException) { }
    }

    void SaveMissed(DateTime at)
    {
        if (!Directory.Exists(shots)) return;
        var to = Path.Combine(Data, "missed"); Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(shots, "*.jpg")) if (Math.Abs((File.GetLastWriteTime(f) - at).TotalSeconds - 1) <= 3) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
    }

    DateTime spectated;

    static Rectangle ToScreen(Rectangle r, Rectangle area, double k) { return new Rectangle(area.Left + (int)(r.Left / k), area.Top + (int)(r.Top / k), (int)(r.Width / k), (int)(r.Height / k)); }

    List<Sighting> Look(ScreenReader reader, Rectangle win, out bool dark)
    {
        var seen = new List<Sighting>(); double k = ScreenReader.BannerScale(win), kd = ScreenReader.DeathScale(win);
        // Take all three pictures first, so they show the same moment.
        using (var label = Grab(ScreenReader.LabelArea(win), k))
        using (var banner = Grab(ScreenReader.BannerArea(win), k))
        using (var end = Grab(ScreenReader.DeathArea(win), kd))
        {
            dark = true; for (int i = 1; i < 12 && dark; i++) for (int j = 1; j < 6; j++) if ((banner.GetPixel(banner.Width * i / 12, banner.Height * j / 6).ToArgb() & 0xffffff) != 0) { dark = false; break; }
            var s = reader.ReadBanner(banner); if (s != null) { s.Box = ToScreen(s.Box, ScreenReader.BannerArea(win), k); seen.Add(s); }
            else
            {
                // The end screen is short, so read it both ways each time and keep the fuller name.
                var a = Parser.Death(reader.Read(end, Point.Empty, 1, true)); var b = Parser.Death(reader.Read(end, Point.Empty, 1, false));
                s = a == null || b != null && NameBook.Key(b.Name).Length > NameBook.Key(a.Name).Length + 1 ? b : a;
                if (s != null) { s.Box = ToScreen(s.Box, ScreenReader.DeathArea(win), kd); seen.Add(s); }
            }
            if (seen.Count == 0) return seen;
            // While watching someone else, what is on screen is theirs, not yours.
            if (Parser.Spectating(reader.Read(label, Point.Empty, 1, false)) || Parser.Spectating(reader.Read(label, Point.Empty, 1, true))) spectated = DateTime.Now;
        }
        if ((DateTime.Now - spectated).TotalSeconds < 1.5) seen.Clear();
        return seen;
    }

    HdrScreen hdr; DateTime hdrChecked; Rectangle hdrWin, described; DateTime describedAt; string hdrFail = "";

    void CloseHdr() { if (hdr != null) hdr.Dispose(); hdr = null; hdrChecked = DateTime.MinValue; }

    // The monitor the game is on, in words. Looked up again when the game moves and every few seconds.
    void Describe(Rectangle win)
    {
        if (win == described && (DateTime.Now - describedAt).TotalSeconds < 10) return;
        described = win; describedAt = DateTime.Now;
        var s = System.Windows.Forms.Screen.FromRectangle(win); var m = MonitorInfo.Of(s.DeviceName);
        var text = m.Name + ", " + win.Width + " \u00d7 " + win.Height + (m.Hz > 1 ? ", " + m.Hz + " Hz" : "") + (m.Hdr ? ", HDR on" : "");
        if (text != Screen) { Screen = text; Changed(); }
    }

    // Picks the right way to copy the screen (HDR or ordinary) and, for HDR, takes the picture all the areas are cut from.
    void Aim(Rectangle win)
    {
        if (win != hdrWin || hdr == null && (DateTime.Now - hdrChecked).TotalSeconds > 5) { CloseHdr(); hdrWin = win; OpenHdr(win); }
        if (hdr == null) return;
        // Switching HDR or the resolution ends the copy; open it again once.
        try { hdr.Take(); } catch (Exception) { CloseHdr(); OpenHdr(win); if (hdr != null) hdr.Take(); }
    }

    void OpenHdr(Rectangle win)
    {
        hdrChecked = DateTime.Now;
        try { hdr = HdrScreen.Open(new Point(win.Left + win.Width / 2, win.Top + win.Height / 2)); hdrFail = ""; }
        catch (Exception) { hdr = null; hdrFail = "HDR is on, but this PC won't share the HDR picture. Kills may be missed until HDR is off."; }
    }

    Bitmap Grab(Rectangle area, double k)
    {
        if (hdr != null)
        {
            // The small once-a-second pictures only need every second or third pixel.
            int step = Math.Max(1, (int)Math.Round(0.99 / k)); if (step < 3) step = 1;
            using (var part = hdr.Crop(area, step)) return Shrink(part, k * step);
        }
        using (var full = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb))
        {
            using (var g = Graphics.FromImage(full)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
            return Shrink(full, k);
        }
    }

    static Bitmap Shrink(Bitmap full, double k)
    {
        var small = new Bitmap((int)(full.Width * k), (int)(full.Height * k), PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.CompositingMode = CompositingMode.SourceCopy; g.DrawImage(full, new Rectangle(0, 0, small.Width, small.Height)); }
        return small;
    }

    // While Fortnite is open (and shortly after): let the replay tracker pick up finished matches, then score the live results.
    void ReplayLoop()
    {
        string scored = null, done = ""; bool first = true; string seen = ""; int tries = 0; DateTime since = DateTime.Now, tried = DateTime.MinValue;
        Load(ref scored, true);
        while (!closing)
        {
            // A finished round: the newest replay has stopped growing and Fortnite has let go of it.
            string now = Newest(); if (now != seen) { seen = now; since = DateTime.Now; tries = 0; }
            bool fresh = now.Length > 0 && now != done && (DateTime.Now - since).TotalSeconds >= 4 && Free(now.Split('|')[0]);
            if (first || fresh && (DateTime.Now - tried).TotalSeconds > 5)
            {
                tried = DateTime.Now; if (!first) { Checking = true; Changed(); }
                try
                {
                    var p = Process.Start(new ProcessStartInfo(Path.Combine(Program, "reader", "BotTracker.exe"), "--now --demos \"" + Demos + "\" --data \"" + Data + "\"") { UseShellExecute = false, CreateNoWindow = true });
                    p.PriorityClass = ProcessPriorityClass.BelowNormal; p.WaitForExit();
                }
                catch (InvalidOperationException) { } // it had already finished
                catch (Exception e) { Checked = "Couldn't check the replays: " + e.Message; Changed(); }
                Load(ref scored, first); Checking = false; Changed();
                // Tried three times at most, then again only when the file changes.
                if (!first && (++tries >= 3 || now.Contains(scored ?? "|none|"))) done = now; first = false;
            }
            for (int i = 0; i < 4 && !closing; i++) Thread.Sleep(500);
        }
    }

    string Newest()
    {
        try { var f = new DirectoryInfo(Demos).GetFiles("*.replay").OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault(); if (f == null) return ""; f.Refresh(); return f.FullName + "|" + new FileInfo(f.FullName).Length; } catch (IOException) { return ""; }
    }

    static bool Free(string file) { try { using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) return true; } catch (IOException) { return false; } }

    void Load(ref string scored, bool quiet)
    {
        try
        {
            var names = Path.Combine(Data, "names.txt"); var stamp = File.GetLastWriteTimeUtc(names);
            if (tracker == null || stamp != namesStamp)
            {
                var book = File.Exists(names) ? NameBook.Load(names) : new NameBook(); namesStamp = stamp;
                // The list that came with the program, for bots you haven't met yet.
                var known = Path.Combine(Program, "botnames.txt"); if (File.Exists(known)) foreach (var n in File.ReadAllLines(known)) book.Add(n);
                lock (gate) { if (tracker == null) tracker = new Tracker(book); else tracker.Book = book; }
            }
            var all = Matches(); var match = all.LastOrDefault();
            if (match != null) { if (!quiet && match.File != scored) Score(match); scored = match.File; }
            finals = all; Changed();
        }
        catch (Exception e) { Checked = "Couldn't load the results: " + e.Message; Changed(); }
    }

    List<Final> Matches()
    {
        var all = new List<Final>(); var file = Path.Combine(Data, "results.txt"); if (!File.Exists(file)) return all;
        foreach (var line in File.ReadAllLines(file, Encoding.UTF8))
        {
            var p = line.Split('\t');
            if (p[0] == "TOTAL") { Totals = p.Skip(1).Take(3).Select(int.Parse).ToArray(); continue; }
            if (p[0] == "MATCH") all.Add(new Final { File = p[1], From = DateTime.Parse(p[2]), To = DateTime.Parse(p[3]) }); else if (all.Count > 0) all.Last().Rows.Add(p);
        }
        return all;
    }

    void Score(Final m)
    {
        var live = Live().Where(e => e.At >= m.From.AddSeconds(-30) && e.At <= m.To.AddSeconds(60)).ToList();
        var solved = new List<string>(); int right = 0, wrong = 0, unsure = 0, missed = 0; var notes = new List<string>(); var left = live.ToList();
        foreach (var r in m.Rows)
        {
            var k = NameBook.Key(r[1]);
            var e = left.FirstOrDefault(x => (x.Kind == Kind.Death) == (r[0] == "D") && NameBook.Distance(NameBook.Key(x.Name), k, 4) <= Math.Min(4, Math.Max(1, k.Length / 3)));
            // Names hidden as "Anonymous[354]" or in other alphabets are matched by time instead.
            TimeSpan at; if (e == null && r.Length > 3 && TimeSpan.TryParse("00:" + r[3], out at)) e = left.FirstOrDefault(x => (x.Kind == Kind.Death) == (r[0] == "D") && Math.Abs((x.At - m.From - at).TotalSeconds) < 6);
            if (e == null) { missed++; notes.Add("missed " + r[1]); TimeSpan t; if (r.Length > 3 && TimeSpan.TryParse("00:" + r[3], out t)) SaveMissed(m.From + t); continue; }
            left.Remove(e);
            if (e.Verdict == Verdict.Unsure || NameBook.Hidden(e.Name))
            {
                Before[m.File + "|" + string.Join("|", r)] = e.Name;
                if (r[2] == "bot" || r[2] == "real") solved.Add((NameBook.Hidden(e.Name) ? e.Name + " was " + r[1] + ", " : r[1] + " was ") + (r[2] == "bot" ? "a bot" : "a human"));
            }
            if (e.Verdict == Verdict.Unsure) { unsure++; notes.Add("unsure " + r[1] + ", read as " + string.Join(" | ", e.Reads.Take(12))); }
            else if ((e.Verdict == Verdict.Bot) == (r[2] == "bot")) right++; else { wrong++; notes.Add("wrong " + r[1]); }
        }
        int extra = left.Count(e => e.Killed || e.Kind == Kind.Death), kills = m.Rows.Count(r => r[0] == "K"), bots = m.Rows.Count(r => r[0] == "K" && r[2] == "bot"), total = m.Rows.Count;
        File.AppendAllText(Path.Combine(Data, "live-accuracy.log"), string.Format("{0:s}  {1}  {2} kills, {3} bots. Live: {4} right, {5} wrong, {6} unsure, {7} missed, {8} extra.{9}{10}", DateTime.Now, m.File, kills, bots, right, wrong, unsure, missed, extra, notes.Count > 0 ? "  [" + string.Join("; ", notes) + "]" : "", Environment.NewLine));
        if (solved.Count > 0) Solved(solved);
        ClearShots(m.To.AddSeconds(5));
        var parts = new List<string>(); if (wrong > 0) parts.Add(wrong + " wrong"); if (missed > 0) parts.Add(missed + " missed"); if (unsure > 0) parts.Add(unsure + " not sure"); if (extra > 0) parts.Add(extra + " extra");
        Checked = total == 0 && extra == 0 ? "Last match had no kills or deaths to check." : "Checked against the replay: " + right + " of " + total + " right during the match" + (parts.Count > 0 ? " (" + string.Join(", ", parts) + ")." : ".");
    }
}
