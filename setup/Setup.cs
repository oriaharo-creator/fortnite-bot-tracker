// The installer and uninstaller. Installs for the current user only, so it needs no administrator rights.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// Where everything goes. "--root <folder>" keeps a test install away from the real one.
class Places
{
    public string Name = "Fortnite Bot Tracker", Program, Data, Menu, UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FortniteBotTracker", RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run"; public bool Test;
    public string Exe { get { return Path.Combine(Program, Name + ".exe"); } }
    public string Remover { get { return Path.Combine(Program, "Uninstall.exe"); } }
    public string Shortcut { get { return Path.Combine(Menu, Name + ".lnk"); } }
    public string List { get { return Path.Combine(Program, "installed-files.txt"); } }
    public string Settings { get { return Path.Combine(Data, "settings.txt"); } }
    // Version 1.0 was called "Bot or Human".
    public static Places Before(string root)
    {
        var p = new Places(root) { Name = "Bot or Human" }; var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (root != null) { p.Program = Path.Combine(root, "old-program"); p.Data = Path.Combine(root, "old-data"); p.UninstallKey = @"Software\BotOrHumanSetupTest\OldUninstall"; }
        else { p.Program = Path.Combine(local, "Programs", p.Name); p.Data = Path.Combine(local, p.Name); p.UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BotOrHuman"; }
        return p;
    }
    public Places Old;
    public Places(string root)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); Program = Path.Combine(local, "Programs", Name); Data = Path.Combine(local, Name); Menu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (root == null) return; Test = true; Program = Path.Combine(root, "program"); Data = Path.Combine(root, "data"); Menu = Path.Combine(root, "menu"); UninstallKey = @"Software\BotOrHumanSetupTest\Uninstall"; RunKey = @"Software\BotOrHumanSetupTest\Run";
    }
}

static class Work
{
    // Asks a running copy to close and waits until it has.
    public static void CloseApp(Places at)
    {
        if (at.Test) return; EventWaitHandle quit;
        if (EventWaitHandle.TryOpenExisting("BotOrHumanQuit", out quit)) { quit.Set(); quit.Dispose(); }
        for (int i = 0; i < 60; i++) { Mutex m; if (!Mutex.TryOpenExisting("BotOrHuman", out m)) { Thread.Sleep(300); return; } m.Dispose(); Thread.Sleep(250); }
        throw new Exception("Fortnite Bot Tracker is still open. Right-click the robot by the clock, choose Quit, then try again.");
    }

    public static Dictionary<string, string> Read(Places at)
    {
        var file = !File.Exists(at.Settings) && at.Old != null ? at.Old.Settings : at.Settings;
        var d = new Dictionary<string, string>(); if (File.Exists(file)) foreach (var l in File.ReadAllLines(file)) { int i = l.IndexOf('='); if (i > 0) d[l.Substring(0, i)] = l.Substring(i + 1); }
        return d;
    }

    public static void Install(Places at, string monitor, bool startup)
    {
        CloseApp(at);
        // Coming from the old name: keep the history and settings, take the rest away.
        if (at.Old != null) { if (Directory.Exists(at.Old.Data) && !Directory.Exists(at.Data)) Retry(() => Directory.Move(at.Old.Data, at.Data)); if (File.Exists(at.Old.List)) Uninstall(at.Old, false); }
        Directory.CreateDirectory(at.Program); Directory.CreateDirectory(at.Data); Directory.CreateDirectory(at.Menu);
        var files = new List<string>();
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload")) using (var zip = new ZipArchive(s))
            foreach (var e in zip.Entries.Where(x => x.Name.Length > 0))
            { var rel = e.FullName.Replace('/', '\\'); var to = Path.Combine(at.Program, rel); Directory.CreateDirectory(Path.GetDirectoryName(to)); Retry(() => e.ExtractToFile(to, true)); files.Add(rel); }
        var me = Application.ExecutablePath; if (!Same(me, at.Remover)) Retry(() => File.Copy(me, at.Remover, true)); files.Add("Uninstall.exe"); files.Add("installed-files.txt"); File.WriteAllLines(at.List, files);
        var set = Read(at); set["monitor"] = monitor; set["startup"] = startup.ToString(); File.WriteAllLines(at.Settings, set.Select(x => x.Key + "=" + x.Value));
        Link(at);
        using (var r = Registry.CurrentUser.CreateSubKey(at.RunKey)) if (startup) r.SetValue("FortniteBotTracker", "\"" + at.Exe + "\" --background"); else r.DeleteValue("FortniteBotTracker", false);
        using (var r = Registry.CurrentUser.CreateSubKey(at.UninstallKey))
        {
            r.SetValue("DisplayName", "Fortnite Bot Tracker"); r.SetValue("DisplayVersion", "1.1.1"); r.SetValue("Publisher", "Fortnite Bot Tracker"); r.SetValue("DisplayIcon", at.Exe); r.SetValue("InstallLocation", at.Program); r.SetValue("UninstallString", "\"" + at.Remover + "\" --uninstall"); r.SetValue("QuietUninstallString", "\"" + at.Remover + "\" --uninstall --quiet");
            r.SetValue("EstimatedSize", (int)(files.Select(f => new FileInfo(Path.Combine(at.Program, f)).Length).Sum() / 1024), RegistryValueKind.DWord); r.SetValue("NoModify", 1); r.SetValue("NoRepair", 1);
        }
    }

    static bool Same(string a, string b) { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
    static void Retry(Action a) { for (int i = 0; ; i++) try { a(); return; } catch (IOException) { if (i == 9) throw; Thread.Sleep(300); } catch (UnauthorizedAccessException) { if (i == 9) throw; Thread.Sleep(300); } }

    static void Link(Places at)
    {
        var t = Type.GetTypeFromProgID("WScript.Shell"); var shell = Activator.CreateInstance(t); var link = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { at.Shortcut }); var lt = link.GetType();
        Action<string, object> put = (k, v) => lt.InvokeMember(k, BindingFlags.SetProperty, null, link, new[] { v });
        put("TargetPath", at.Exe); put("WorkingDirectory", at.Program); put("Description", "Shows who's a bot and who's human in Fortnite"); lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
    }

    // Removes only what setup put there. Match history stays unless asked.
    public static void Uninstall(Places at, bool history)
    {
        CloseApp(at);
        if (File.Exists(at.List)) { foreach (var f in File.ReadAllLines(at.List)) { var p = Path.GetFullPath(Path.Combine(at.Program, f)); if (p.StartsWith(Path.GetFullPath(at.Program) + "\\", StringComparison.OrdinalIgnoreCase) && File.Exists(p)) Retry(() => File.Delete(p)); } }
        Empty(Path.Combine(at.Program, "reader")); Empty(at.Program); if (File.Exists(at.Shortcut)) File.Delete(at.Shortcut);
        using (var r = Registry.CurrentUser.CreateSubKey(at.RunKey)) r.DeleteValue("FortniteBotTracker", false); Registry.CurrentUser.DeleteSubKeyTree(at.UninstallKey, false);
        if (!history) return;
        foreach (var f in new[] { "history.json", "results.txt", "names.txt", "report.html", "settings.txt", "live-accuracy.log" }) { var p = Path.Combine(at.Data, f); if (File.Exists(p)) File.Delete(p); }
        var missed = Path.Combine(at.Data, "missed"); if (Directory.Exists(missed)) foreach (var f in Directory.GetFiles(missed, "*.jpg")) File.Delete(f); Empty(missed); Empty(at.Data);
    }
    static void Empty(string d) { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); }

    // Reading finished replays needs Microsoft's .NET 10; the live labels don't.
    public static bool HasNet() { try { return Directory.GetDirectories(Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"dotnet\shared\Microsoft.NETCore.App"), "10.*").Length > 0; } catch (IOException) { return false; } }
}

class SetupWindow : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int n);
    [DllImport("user32.dll")] static extern int GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    readonly Places at; readonly bool removing; bool done, busy; readonly Look look = Look.Now(); float dpi = 1; string title, text;
    readonly Label pick = new Label { Text = "Open the window on" }; readonly MonitorBox where = new MonitorBox();
    readonly CheckBox tick = new CheckBox(); readonly Button go = new Button { FlatStyle = FlatStyle.Flat }, cancel = new Button { Text = "Cancel", FlatStyle = FlatStyle.Flat };
    int S(int v) { return (int)Math.Round(v * dpi); }
    Font F(float size, FontStyle s) { return new Font("Trebuchet MS", size * 96 / 72 * dpi, s, GraphicsUnit.Pixel); }

    public SetupWindow(Places p, bool remove)
    {
        at = p; removing = remove; bool update = File.Exists(at.Exe) || at.Old != null && File.Exists(at.Old.Exe); var set = Work.Read(at); string v;
        Text = removing ? "Uninstall Fortnite Bot Tracker" : "Fortnite Bot Tracker Setup"; Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); AutoScaleMode = AutoScaleMode.None; FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.Manual; DoubleBuffered = true; BackColor = look.Back; ForeColor = look.Ink;
        title = removing ? "Remove Fortnite Bot Tracker?" : "Fortnite Bot Tracker"; text = removing ? "This takes the app off your PC and out of the Start menu." : "Shows who's a bot and who's human while you play Fortnite. It goes in your Start menu.";
        go.Text = removing ? "Uninstall" : update ? "Update" : "Install"; tick.Text = removing ? "Also delete my match history and totals" : "Start with Windows and wait for Fortnite"; tick.Checked = !removing && (!set.TryGetValue("startup", out v) || v != "False");
        if (!removing) { var saved = set.TryGetValue("monitor", out v) ? v : ""; var list = MonitorChoice.All(saved); foreach (var m in list) where.Items.Add(m); where.SelectedIndex = MonitorChoice.Find(list, saved); Controls.Add(pick); Controls.Add(where); }
        Controls.Add(tick); Controls.Add(go); Controls.Add(cancel); AcceptButton = go; CancelButton = cancel; cancel.Click += delegate { Close(); }; go.Click += Go;
        int dark = Look.Dark ? 1 : 0; DwmSetWindowAttribute(Handle, 20, ref dark, 4); Lay(true); FormClosing += (s, x) => { if (busy) x.Cancel = true; };
    }

    void Lay(bool centre)
    {
        dpi = GetDpiForWindow(Handle) / 96f; ClientSize = new Size(S(470), S(removing ? 230 : 270)); int y = S(118);
        pick.Font = where.Font = tick.Font = go.Font = cancel.Font = F(10, FontStyle.Regular);
        if (!removing) { int w = TextRenderer.MeasureText(pick.Text, pick.Font).Width + S(8); pick.SetBounds(S(26), y + S(4), w, S(24)); where.BackColor = look.Line; where.ForeColor = look.Ink; where.SetBounds(S(26) + w, y, ClientSize.Width - S(54) - w, S(28)); y += S(42); }
        tick.SetBounds(S(28), y, S(420), S(28)); int by = ClientSize.Height - S(54);
        foreach (var b in new[] { go, cancel }) { b.BackColor = look.Line; b.ForeColor = look.Ink; b.FlatAppearance.BorderSize = 0; }
        go.BackColor = look.Human; go.ForeColor = Look.Dark ? Color.Black : Color.White; go.SetBounds(ClientSize.Width - S(136), by, S(110), S(34)); cancel.SetBounds(ClientSize.Width - S(256), by, S(110), S(34));
        if (centre) { var a = Screen.PrimaryScreen.WorkingArea; Location = new Point(a.Left + (a.Width - Width) / 2, a.Top + (a.Height - Height) / 2); } Invalidate();
    }
    protected override void WndProc(ref Message m) { base.WndProc(ref m); if (m.Msg == 0x02E0) Lay(false); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Look.Face(e.Graphics, new RectangleF(S(26), S(28), S(46), S(46)), Verdict.Bot, look.Bot); var wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(e.Graphics, title, F(17, FontStyle.Bold), new Rectangle(S(88), S(22), ClientSize.Width - S(110), S(34)), look.Ink, wrap);
        TextRenderer.DrawText(e.Graphics, text, F(10, FontStyle.Regular), new Rectangle(S(88), S(56), ClientSize.Width - S(114), S(done ? 130 : 56)), look.Soft, wrap);
    }

    void Go(object o, EventArgs x)
    {
        if (done) { if (!removing) Process.Start(new ProcessStartInfo(at.Exe, at.Test ? "--test none --data \"" + at.Data + "\"" : "") { WorkingDirectory = at.Program, UseShellExecute = false }); Close(); return; }
        busy = true; go.Enabled = cancel.Enabled = where.Enabled = tick.Enabled = false; go.Text = removing ? "Removing\u2026" : "Installing\u2026"; bool on = tick.Checked; var mon = removing ? "" : ((MonitorChoice)where.SelectedItem).Saved;
        new Thread(() =>
        {
            string wrong = null; try { if (removing) Work.Uninstall(at, on); else Work.Install(at, mon, on); } catch (Exception e) { wrong = e.Message; }
            BeginInvoke((Action)delegate
            {
                busy = false; go.Enabled = cancel.Enabled = where.Enabled = tick.Enabled = true;
                if (wrong != null) { title = removing ? "Couldn't remove it" : "Couldn't install it"; text = wrong; go.Text = "Try again"; Invalidate(); return; }
                done = true; pick.Visible = where.Visible = tick.Visible = cancel.Visible = false; title = removing ? "It's gone" : "Ready"; go.Text = removing ? "Close" : "Open it";
                text = removing ? (on ? "Your match history was deleted too." : "Your match history was kept, in case you come back.") : "Fortnite Bot Tracker is in your Start menu. Press the Windows key and type its name." + (Work.HasNet() ? "" : "\n\nTo check finished replays it also needs the free .NET 10 Runtime from Microsoft. Live labels work without it."); Invalidate();
            });
        }) { IsBackground = false }.Start();
    }

    [STAThread]
    static int Main(string[] args)
    {
        Func<string, string> opt = k => { int i = Array.IndexOf(args, k); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }; var at = new Places(opt("--root")) { Old = Places.Before(opt("--root")) }; bool remove = args.Contains("--uninstall"), quiet = args.Contains("--quiet");
        // A program can't delete itself, so the uninstaller works from a temporary copy.
        if (remove && string.Equals(Application.ExecutablePath, at.Remover, StringComparison.OrdinalIgnoreCase))
        { var copy = Path.Combine(Path.GetTempPath(), "FortniteBotTrackerUninstall.exe"); File.Copy(Application.ExecutablePath, copy, true); using (var p = Process.Start(new ProcessStartInfo(copy, string.Join(" ", args.Select(a => "\"" + a + "\""))) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() })) { } return 0; }
        SetProcessDpiAwarenessContext(new IntPtr(-4)); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        if (quiet)
        {
            try { if (remove) Work.Uninstall(at, args.Contains("--delete-history")); else { var s = Work.Read(at); string m, u; Work.Install(at, opt("--monitor") ?? (s.TryGetValue("monitor", out m) ? m : ""), !s.TryGetValue("startup", out u) || u != "False"); } return 0; }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        }
        Application.Run(new SetupWindow(at, remove)); return 0;
    }
}
