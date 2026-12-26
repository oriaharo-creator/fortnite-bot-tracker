using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

// What Windows says about the monitor Fortnite is on.
public class MonitorInfo
{
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint f, out uint p, out uint m);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint f, ref uint p, byte[] pa, ref uint m, byte[] ma, IntPtr t);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] b);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string dev, int mode, byte[] dm);

    public string Name = "Monitor", Key = ""; public int Hz; public bool Hdr; // Key stays the same for a monitor across restarts

    static byte[] Ask(int type, int size, byte[] path, int at)
    {
        var b = new byte[size]; BitConverter.GetBytes(type).CopyTo(b, 0); BitConverter.GetBytes(size).CopyTo(b, 4); Array.Copy(path, at, b, 8, 12);
        return DisplayConfigGetDeviceInfo(b) == 0 ? b : null;
    }

    public static MonitorInfo Of(string device)
    {
        var r = new MonitorInfo();
        var dm = new byte[220]; BitConverter.GetBytes((short)220).CopyTo(dm, 68);
        if (EnumDisplaySettingsW(device, -1, dm)) r.Hz = BitConverter.ToInt32(dm, 184);
        uint p, m; if (GetDisplayConfigBufferSizes(2, out p, out m) != 0) return r; var pa = new byte[p * 72]; var ma = new byte[m * 64];
        if (QueryDisplayConfig(2, ref p, pa, ref m, ma, IntPtr.Zero) != 0) return r;
        for (int i = 0; i < p; i++)
        {
            var s = Ask(1, 84, pa, i * 72); if (s == null || Encoding.Unicode.GetString(s, 20, 64).Split('\0')[0] != device) continue;
            var t = Ask(2, 420, pa, i * 72 + 20); if (t != null) { var n = Encoding.Unicode.GetString(t, 36, 128).Split('\0')[0].Trim(); r.Name = n.Length > 0 ? n : "Built-in screen"; r.Key = Encoding.Unicode.GetString(t, 164, 256).Split('\0')[0]; }
            var c = Ask(9, 32, pa, i * 72 + 20); r.Hdr = c != null && (c[20] & 2) != 0;
        }
        return r;
    }
}

// One line in the "Open the window on" list. Saved as "key|name"; empty means automatic.
public class MonitorChoice
{
    public string Saved = "", Text = "Automatic (away from Fortnite)";
    public override string ToString() { return Text; }

    public static List<MonitorChoice> All(string saved)
    {
        var list = new List<MonitorChoice> { new MonitorChoice() }; var screens = Screen.AllScreens.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.Left).ToList(); var info = screens.Select(s => MonitorInfo.Of(s.DeviceName)).ToList();
        for (int i = 0; i < screens.Count; i++)
        {
            int same = info.Take(i + 1).Count(x => x.Name == info[i].Name); bool twins = info.Count(x => x.Name == info[i].Name) > 1;
            list.Add(new MonitorChoice { Saved = info[i].Key + "|" + info[i].Name, Text = info[i].Name + (twins ? " " + same : "") + (screens[i].Primary ? " (main)" : "") });
        }
        // Keep an unplugged choice: it is used again when the monitor is back.
        if (saved.Length > 0 && !list.Any(m => Same(m.Saved, saved))) list.Add(new MonitorChoice { Saved = saved, Text = saved.Split('|').Last() + " (not connected)" });
        return list;
    }

    static bool Same(string a, string b) { return a.Split('|')[0] == b.Split('|')[0]; }
    public static int Find(List<MonitorChoice> list, string saved) { int i = list.FindIndex(m => Same(m.Saved, saved)); return Math.Max(0, i); }

    // The chosen monitor when it is connected, otherwise one the game is not on.
    public static Screen Pick(string saved, Rectangle game)
    {
        var chosen = saved.Length == 0 ? null : Screen.AllScreens.FirstOrDefault(s => Same(MonitorInfo.Of(s.DeviceName).Key, saved)); if (chosen != null) return chosen;
        var g = game.IsEmpty ? Screen.PrimaryScreen.Bounds : game; var mid = new Point(g.Left + g.Width / 2, g.Top + g.Height / 2);
        return Screen.AllScreens.FirstOrDefault(s => !s.Bounds.Contains(mid)) ?? Screen.PrimaryScreen;
    }
}

// A drop-down that follows the app's colours; Windows' own stays white in dark mode.
class MonitorBox : ComboBox
{
    public Look L = Look.Now();
    public MonitorBox() { DropDownStyle = ComboBoxStyle.DropDownList; DrawMode = DrawMode.OwnerDrawFixed; AccessibleName = "Open the window on"; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }
    const TextFormatFlags one = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
    protected override void OnPaint(PaintEventArgs e)
    {
        int h = Height, u = Math.Max(1, h / 14); e.Graphics.Clear(L.Line); if (Focused) using (var p = new Pen(L.Human, u)) e.Graphics.DrawRectangle(p, u / 2, u / 2, Width - u, h - u);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(h / 5, 0, Width - h - h / 5, h), Enabled ? L.Ink : L.Soft, one);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; float x = Width - h * 0.55f, y = h * 0.44f, a = h * 0.15f; using (var p = new Pen(L.Soft, h / 18f)) e.Graphics.DrawLines(p, new[] { new PointF(x - a, y), new PointF(x, y + a), new PointF(x + a, y) });
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return; bool on = (e.State & DrawItemState.Selected) != 0; using (var b = new SolidBrush(on ? L.Human : L.Line)) e.Graphics.FillRectangle(b, e.Bounds);
        var r = e.Bounds; r.X += r.Height / 5; r.Width -= r.Height / 5; TextRenderer.DrawText(e.Graphics, Items[e.Index].ToString(), Font, r, on ? (Look.Dark ? Color.Black : Color.White) : L.Ink, one);
    }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); ItemHeight = Math.Max(14, Font.Height + 4); }
    protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}
