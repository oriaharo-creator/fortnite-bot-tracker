using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

class Row { public string Header, Name, Note; public Verdict V; }

// The scrolling list of matches and people.
class People : ScrollableControl
{
    public List<Row> Rows = new List<Row>(); public Look L; public Func<float, FontStyle, Font> F; public Func<int, int> S; public string Empty = "";
    public People() { DoubleBuffered = true; SetStyle(ControlStyles.ResizeRedraw, true); AutoScroll = true; TabStop = true; AccessibleRole = AccessibleRole.List; }
    int High(Row r) { return S(r.Header != null ? 44 : 54); }
    public void Set(List<Row> rows)
    {
        Rows = rows; AutoScrollMinSize = new Size(0, rows.Sum(r => High(r)) + S(8));
        AccessibleName = "Kills and deaths"; AccessibleDescription = string.Join("; ", rows.Select(r => r.Header ?? r.Name + " " + Word(r.V) + ", " + r.Note)); Invalidate();
    }
    public static string Word(Verdict v) { return v == Verdict.Bot ? "Bot" : v == Verdict.Real ? "Human" : "Not sure"; }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (FindForm().ContainsFocus) Focus(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(L.Back); int y = AutoScrollPosition.Y, x = S(24), right = ClientSize.Width - S(24);
        const TextFormatFlags size = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding, one = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        if (Rows.Count == 0) { TextRenderer.DrawText(g, Empty, F(10.5f, FontStyle.Regular), new Rectangle(x, S(16), right - x, S(80)), L.Soft, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding); return; }
        foreach (var r in Rows)
        {
            int h = High(r);
            if (y + h > 0 && y < ClientSize.Height)
            {
                if (r.Header != null) { TextRenderer.DrawText(g, r.Header, F(10, FontStyle.Bold), new Rectangle(x, y + S(18), right - x, S(22)), L.Soft, one); }
                else
                {
                    var word = Word(r.V); var wf = F(12, FontStyle.Bold); int ww = TextRenderer.MeasureText(g, word, wf, Size.Empty, size).Width;
                    var nf = F(12, FontStyle.Regular); int nx = x + S(38), room = right - nx - ww - S(14), nw = Math.Min(room, TextRenderer.MeasureText(g, r.Name, nf, Size.Empty, size).Width);
                    Look.Face(g, new RectangleF(x, y + S(13), S(25), S(25)), r.V, L.Of(r.V));
                    TextRenderer.DrawText(g, r.Name, nf, new Rectangle(nx, y + S(6), nw + S(2), S(24)), L.Ink, one);
                    // The verdict sits right beside the name, not across the window.
                    TextRenderer.DrawText(g, word, wf, new Rectangle(nx + nw + S(10), y + S(6), ww + S(4), S(24)), L.Of(r.V), one);
                    TextRenderer.DrawText(g, r.Note, F(9.5f, FontStyle.Regular), new Rectangle(nx, y + S(29), right - nx, S(20)), L.Soft, one);
                }
            }
            y += h;
        }
    }
}

class MainWindow : Form
{
    readonly Engine engine; readonly App app; Look look = Look.Now(); float dpi = 1;
    readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
    readonly People people = new People(); readonly Panel top = new Panel(), bottom = new Panel(); readonly CheckBox[] checks; readonly MonitorBox where = new MonitorBox(); readonly Label whereText = new Label { Text = "Open this window on" }; bool filling;
    const string face = "Trebuchet MS";
    string headline = "", sub = ""; readonly string[] stats = { "0", "0", "0" };
    static readonly string[] statNames = { "humans killed", "bots killed", "K/D vs humans" };

    int S(int v) { return (int)Math.Round(v * dpi); }
    Font F(float size, FontStyle s) { var k = size + "|" + s + "|" + dpi; Font f; if (!fonts.TryGetValue(k, out f)) fonts[k] = f = new Font(face, size * 96 / 72 * dpi, s, GraphicsUnit.Pixel); return f; }

    public MainWindow(Engine e, App a)
    {
        engine = e; app = a; Text = "Fortnite Bot Tracker"; using (var i = typeof(MainWindow).Assembly.GetManifestResourceStream("icon")) Icon = i != null ? new Icon(i) : app.Picture; AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual; KeyPreview = true;
        people.F = F; people.S = S; people.Dock = DockStyle.Fill; top.Dock = DockStyle.Top; bottom.Dock = DockStyle.Bottom;
        typeof(Panel).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(top, true, null);
        checks = new[] { Check("Show it beside the name in the game", "label"), Check("Start with Windows and wait for Fortnite", "startup") };
        foreach (var c in checks) bottom.Controls.Add(c);
        bottom.Controls.Add(whereText); bottom.Controls.Add(where); bottom.Resize += delegate { Arrange(); };
        where.DropDown += delegate { FillMonitors(); }; where.SelectedIndexChanged += delegate { if (!filling && where.SelectedItem != null) { app.Monitor = ((MonitorChoice)where.SelectedItem).Saved; Place(); } };
        top.Paint += PaintTop; top.Resize += delegate { top.Invalidate(); };
        Controls.Add(people); Controls.Add(bottom); Controls.Add(top);
        IntPtr h = Handle; dpi = Native.GetDpiForWindow(h) / 96f; Style(); Place(); FillMonitors();
        FormClosing += (s, x) => { if (x.CloseReason == CloseReason.UserClosing) { x.Cancel = true; Hide(); app.HiddenOnce(); } };
        SystemEvents.UserPreferenceChanged += delegate { if (IsHandleCreated) BeginInvoke((Action)delegate { look = Look.Now(); Style(); }); };
        Fill();
    }

    // Puts the window on the chosen monitor, sized for that monitor's scaling.
    void Place()
    {
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
        var area = MonitorChoice.Pick(app.Monitor, engine.GameArea).WorkingArea;
        Location = new Point(area.Left + 60, area.Top + 60); dpi = Native.GetDpiForWindow(Handle) / 96f; Style();
        ClientSize = new Size(Math.Min(S(460), area.Width - 80), Math.Min(S(700), area.Height - 140));
    }

    void FillMonitors()
    {
        filling = true; var list = MonitorChoice.All(app.Monitor); where.Items.Clear(); foreach (var m in list) where.Items.Add(m); where.SelectedIndex = MonitorChoice.Find(list, app.Monitor); filling = false;
    }

    void Arrange() { int left = S(24) + TextRenderer.MeasureText(whereText.Text, whereText.Font).Width + S(8); whereText.SetBounds(S(22), S(82), left - S(22), S(24)); where.SetBounds(left, S(79), Math.Max(S(120), Math.Min(S(270), bottom.Width - left - S(24))), S(28)); }

    CheckBox Check(string text, string key)
    {
        var c = new CheckBox { Text = text, Checked = app.Get(key), AutoSize = false, FlatStyle = FlatStyle.Standard };
        c.CheckedChanged += delegate { app.Set(key, c.Checked); }; return c;
    }
    public void Sync() { var k = new[] { "label", "startup" }; for (int i = 0; i < 2; i++) checks[i].Checked = app.Get(k[i]); }

    void Style()
    {
        // Fonts are kept, not disposed: a control goes on using its old font when the new one is equal to it.
        BackColor = top.BackColor = bottom.BackColor = people.BackColor = look.Back; ForeColor = look.Ink; people.L = look;
        int dark = Look.Dark ? 1 : 0; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        MinimumSize = new Size(S(380), S(460)); top.Height = S(246); bottom.Height = S(122);
        for (int i = 0; i < 2; i++) { checks[i].Font = F(10, FontStyle.Regular); checks[i].ForeColor = look.Ink; checks[i].SetBounds(S(24), S(10) + S(32) * i, S(400), S(30)); }
        whereText.Font = where.Font = F(10, FontStyle.Regular); whereText.ForeColor = where.ForeColor = look.Ink; where.BackColor = look.Line; where.L = look; Arrange();
        Native.SetWindowTheme(people.Handle, Look.Dark ? "DarkMode_Explorer" : "Explorer", null);
        people.Set(people.Rows); Invalidate(true);
    }

    protected override void WndProc(ref Message m)
    {
        // Moved to a monitor with different scaling: resize everything to match.
        if (m.Msg == 0x02E0) { dpi = (m.WParam.ToInt64() & 0xffff) / 96f; var r = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT)); MinimumSize = Size.Empty; SetBounds(r.L, r.T, r.R - r.L, r.B - r.T); if (people.L != null) Style(); return; }
        base.WndProc(ref m);
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); base.OnKeyDown(e); }

    static readonly string[] small = { "no", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine" };
    static string Count(int n, string what) { return (n < 10 ? small[n] : n.ToString()) + " " + what + (n == 1 ? "" : "s"); }
    static string Upper(string s) { return char.ToUpper(s[0]) + s.Substring(1); }
    static Verdict Judge(string s) { return s == "bot" ? Verdict.Bot : s == "real" ? Verdict.Real : Verdict.Unsure; }
    static string Clock(DateTime t) { return t.ToShortTimeString().ToLower(); }

    public void Fill()
    {
        var finals = engine.Finals(); var rows = new List<Row>();
        // The replay's answer replaces what was read live once a match is over.
        var end = finals.Count > 0 ? finals.Max(f => f.To).AddSeconds(30) : DateTime.MinValue;
        var live = engine.Live().Where(e => e.At > end && (e.Killed || e.Kind == Kind.Death || e.Kind == Kind.Knock)).Reverse().ToList();
        if (live.Count > 0)
        {
            rows.Add(new Row { Header = "This match" });
            foreach (var e in live) rows.Add(new Row { Name = e.Name, V = e.Verdict, Note = (e.Kind == Kind.Death ? "Killed you" : e.Killed ? "You killed them" : "You knocked them") + " at " + Clock(e.At) });
        }
        foreach (var f in finals.AsEnumerable().Reverse())
        {
            rows.Add(new Row { Header = (f == finals.Last() ? "Last match, " : f.From.Date == DateTime.Today ? "Match at " : f.From.ToString("ddd ")) + Clock(f.From) });
            if (f.Rows.Count == 0) rows[rows.Count - 1].Header += ": no kills";
            foreach (var r in f.Rows.AsEnumerable().Reverse()) { TimeSpan t; string was; engine.Before.TryGetValue(f.File + "|" + string.Join("|", r), out was); var ok = r.Length > 3 && TimeSpan.TryParse("00:" + r[3], out t) ? " at " + Clock(f.From + TimeSpan.Parse("00:" + r[3])) : ""; rows.Add(new Row { Name = r[1], V = Judge(r[2]), Note = (r[0] == "D" ? "Killed you" : "You killed them") + ok + (was != null && NameBook.Hidden(was) ? ", shown as " + was : "") }); }
        }
        people.Empty = "People you kill, and whoever kills you, will be listed here."; people.Set(rows);

        var kills = live.Count > 0 ? live.Where(e => e.Killed).Select(e => e.Verdict).ToList() : finals.Count > 0 ? finals.Last().Rows.Where(r => r[0] == "K").Select(r => Judge(r[2])).ToList() : new List<Verdict>();
        int b = kills.Count(v => v == Verdict.Bot), h = kills.Count(v => v == Verdict.Real), u = kills.Count - b - h;
        var parts = new List<string>(); if (h > 0) parts.Add(Count(h, "human")); if (b > 0) parts.Add(Count(b, "bot")); if (u > 0) parts.Add((u < 10 ? small[u] : u.ToString()) + " not sure");
        headline = kills.Count == 0 ? "No kills yet" : Upper(parts.Count == 3 ? parts[0] + ", " + parts[1] + " and " + parts[2] : string.Join(" and ", parts));
        sub = engine.Checking && live.Any(e => e.Kind == Kind.Death) ? "Round over, checking the replay\u2026" : live.Count > 0 ? "So far this match" : finals.Count > 0 && kills.Count > 0 ? "Killed in your last match" : ""; if (live.Count == 0 && kills.Count == 0 && finals.Count > 0) headline = "No kills last match";
        var all = engine.Totals; int bots = all[0] + live.Count(e => e.Killed && e.Verdict == Verdict.Bot), humans = all[1] + live.Count(e => e.Killed && e.Verdict == Verdict.Real), deaths = all[2] + live.Count(e => e.Kind == Kind.Death && e.Verdict == Verdict.Real);
        stats[0] = humans.ToString("N0"); stats[1] = bots.ToString("N0"); stats[2] = (humans / (double)Math.Max(1, deaths)).ToString("0.00");
        top.AccessibleName = "All time: " + string.Join(", ", stats.Select((s, i) => s + " " + statNames[i])) + ". " + headline + ". " + sub + ". " + engine.Status + ". " + engine.Screen + ". " + (engine.Problem.Length > 0 ? engine.Problem : engine.Checked); top.Invalidate();
    }

    void PaintTop(object o, PaintEventArgs e)
    {
        var g = e.Graphics; int x = S(24), w = top.Width - S(48); const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis, one = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
        bool on = engine.Status.StartsWith("Watching"); g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(on ? Color.FromArgb(76, 175, 80) : look.Soft)) g.FillEllipse(b, x, S(25), S(8), S(8));
        TextRenderer.DrawText(g, engine.Status, F(10, FontStyle.Regular), new Rectangle(x + S(16), S(18), w - S(16), S(22)), look.Ink, one);
        TextRenderer.DrawText(g, engine.Screen, F(9.5f, FontStyle.Regular), new Rectangle(x + S(16), S(39), w - S(16), S(20)), look.Soft, one);
        TextRenderer.DrawText(g, headline, F(19, FontStyle.Bold), new Rectangle(x, S(72), w, S(66)), look.Ink, wrap);
        int lines = TextRenderer.MeasureText(g, headline, F(19, FontStyle.Bold), new Size(w, 0), wrap).Height; int y = S(72) + Math.Min(lines, S(64)) + S(4);
        bool bad = engine.Problem.Length > 0; var note = bad ? engine.Problem : sub + (engine.Checked.Length > 0 && !sub.StartsWith("So") ? (sub.Length > 0 ? ". " : "") + engine.Checked : "");
        TextRenderer.DrawText(g, note, F(9.5f, FontStyle.Regular), new Rectangle(x, y, w, S(176) - y), bad ? look.Bot : look.Soft, wrap);
        // All-time numbers, from every saved replay plus the match being played.
        for (int i = 0; i < 3; i++)
        {
            var at = new Rectangle(x + w * i / 3, S(180), w / 3 - S(6), S(30)); var c = i == 0 ? look.Human : i == 1 ? look.Bot : look.Ink;
            TextRenderer.DrawText(g, stats[i], F(17, FontStyle.Bold), at, c, one); at.Offset(0, S(31)); at.Height = S(20); TextRenderer.DrawText(g, statNames[i], F(9.5f, FontStyle.Regular), at, look.Soft, one);
        }
        using (var p = new Pen(look.Line)) g.DrawLine(p, x, top.Height - 1, x + w, top.Height - 1);
    }
}

// Lives beside the clock. Owns the settings, the window and the in-game label.
class App : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "FortniteBotTracker";
    readonly Engine engine; readonly NotifyIcon tray; readonly Overlay overlay = new Overlay(); MainWindow window; readonly SynchronizationContext ui;
    readonly Dictionary<string, bool> set = new Dictionary<string, bool> { { "label", true }, { "startup", true }, { "told", false } };
    readonly string file; readonly bool test; public readonly Icon Picture; readonly List<ToolStripMenuItem> items = new List<ToolStripMenuItem>();

    public App(Engine e, bool background, bool testing)
    {
        engine = e; test = testing; file = Path.Combine(e.Data, "settings.txt");
        IntPtr h = overlay.Handle; ui = new WindowsFormsSynchronizationContext();
        try { foreach (var l in File.ReadAllLines(file)) { var p = l.Split('='); bool v; if (p[0] == "monitor") monitor = l.Substring(8); else if (p.Length == 2 && set.ContainsKey(p[0]) && bool.TryParse(p[1], out v)) set[p[0]] = v; } } catch (IOException) { }
        using (var b = new Bitmap(32, 32)) { using (var g = Graphics.FromImage(b)) Look.Face(g, new RectangleF(1, 1, 30, 30), Verdict.Bot, Color.FromArgb(255, 170, 64)); Picture = Icon.FromHandle(b.GetHicon()); }
        var menu = new ContextMenuStrip(); menu.Items.Add("Open", null, delegate { Open(); }); menu.Items.Add(new ToolStripSeparator());
        foreach (var k in new[] { new[] { "label", "Show it beside the name in the game" }, new[] { "startup", "Start with Windows" } })
        { var key = k[0]; var it = new ToolStripMenuItem(k[1]) { Tag = key }; it.Click += delegate { Set(key, !Get(key)); if (window != null) window.Sync(); }; items.Add(it); menu.Items.Add(it); }
        menu.Items.Add(new ToolStripSeparator()); menu.Items.Add("Quit", null, delegate { Quit(); });
        menu.Opening += delegate { foreach (var it in items) it.Checked = Get((string)it.Tag); };
        tray = new NotifyIcon { Icon = Picture, Text = "Fortnite Bot Tracker", ContextMenuStrip = menu, Visible = true }; tray.MouseClick += (s, x) => { if (x.Button == MouseButtons.Left) Open(); }; tray.BalloonTipClicked += delegate { Open(); };
        engine.Changed = () => Ui(Refresh);
        engine.GameChanged = on => Ui(() => { if (on) tray.ShowBalloonTip(4000, "Fortnite is open", "I'll show who's a bot and who's human as you play.", ToolTipIcon.None); else overlay.Clear(); });
        engine.Solved = list => Ui(() => tray.ShowBalloonTip(6000, "The replay is in", string.Join("\n", list.Take(5)), ToolTipIcon.None));
        engine.Label = (ev, win) => Ui(() => { if (Get("label")) overlay.Say(ev.Verdict, ev.Box, win); });
        if (!test) Startup();
        engine.Start(); if (!background) Open();
    }

    public bool Testing { get { return test; } }
    void Ui(Action a) { ui.Post(delegate { a(); }, null); }
    public bool Get(string k) { return set[k]; }
    public void Set(string k, bool v) { if (set[k] == v) return; set[k] = v; Save(); if (k == "startup" && !test) Startup(); if (k == "label" && !v) overlay.Clear(); }

    string monitor = ""; public string Monitor { get { return monitor; } set { if (monitor == value) return; monitor = value; Save(); } }
    void Save() { try { File.WriteAllLines(file, set.Select(x => x.Key + "=" + x.Value).Concat(new[] { "monitor=" + monitor })); } catch (IOException) { } }

    // Adds or removes this program from the list Windows starts at sign-in.
    void Startup()
    {
        try { using (var r = Registry.CurrentUser.CreateSubKey(RunKey)) if (Get("startup")) r.SetValue(RunName, "\"" + Application.ExecutablePath + "\" --background"); else r.DeleteValue(RunName, false); } catch (Exception) { }
    }

    void Refresh()
    {
        if (window != null && window.Visible) window.Fill();
        var t = "Fortnite Bot Tracker: " + engine.Status; tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
    }

    public void Open() { if (window == null) window = new MainWindow(engine, this); if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal; window.Show(); window.Fill(); if (!test) window.Activate(); }
    public void OpenLater() { Ui(Open); }
    public void QuitLater() { Ui(Quit); }
    public void HiddenOnce() { if (Get("told")) return; Set("told", true); tray.ShowBalloonTip(5000, "Still running", "I'm down here by the clock. Right-click me to quit.", ToolTipIcon.None); }
    void Quit() { engine.Stop(); overlay.Clear(); tray.Visible = false; ExitThread(); }

    [STAThread]
    static void Main(string[] args)
    {
        bool test = args.Contains("--test"); string id = "BotOrHuman" + (test ? "Test" : ""); bool mine;
        var one = new Mutex(true, id, out mine); var open = new EventWaitHandle(false, EventResetMode.AutoReset, id + "Open"); var quit = new EventWaitHandle(false, EventResetMode.AutoReset, id + "Quit");
        if (args.Contains("--quit")) { if (!mine) quit.Set(); return; }
        // Already running: just bring its window up.
        if (!mine) { if (!args.Contains("--background")) { Native.AllowSetForegroundWindow(-1); open.Set(); } return; }
        Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        Engine.ClearShots(DateTime.Now.AddHours(-2));
        int d = Array.IndexOf(args, "--data"); var data = d >= 0 && d + 1 < args.Length ? args[d + 1] : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fortnite Bot Tracker");
        var engine = new Engine(AppDomain.CurrentDomain.BaseDirectory, data);
        int i = Array.IndexOf(args, "--test"); if (i >= 0 && i + 1 < args.Length) engine.Process0 = args[i + 1]; i = Array.IndexOf(args, "--demos"); if (test && i >= 0 && i + 1 < args.Length) engine.Demos = args[i + 1];
        var app = new App(engine, args.Contains("--background"), test);
        new Thread(() => { while (true) if (WaitHandle.WaitAny(new WaitHandle[] { open, quit }) == 0) app.OpenLater(); else app.QuitLater(); }) { IsBackground = true }.Start();
        Application.Run(app); GC.KeepAlive(one);
    }
}
