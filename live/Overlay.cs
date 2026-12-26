using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// The word BOT or HUMAN beside a name on the game screen. This is a separate window that lies on top;
// clicks pass straight through it, it never takes focus, and it is gone when there is nothing to say.
class Overlay : Form
{
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Point pos, ref Size size, IntPtr src, ref Point from, int key, ref Blend b, int flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }

    string drawn = ""; Point at; DateTime until; readonly Timer timer = new Timer { Interval = 100 };

    public Overlay()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; Text = "Bot or human label";
        timer.Tick += delegate { if (DateTime.Now > until) Clear(); };
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams { get { var c = base.CreateParams; c.ExStyle |= 0x80000 | 0x20 | 0x8000000 | 0x80 | 0x8; return c; } } // layered, click-through, no focus, no taskbar, on top

    public void Clear() { timer.Stop(); if (Visible) Hide(); drawn = ""; }

    // box: what to sit beside, game: the game window, both in screen pixels.
    public void Say(Verdict v, Rectangle box, Rectangle game)
    {
        double u = Math.Min(game.Width / 1920.0, game.Height / 1080.0);
        int h = (int)(34 * u); string word = v == Verdict.Bot ? "BOT" : v == Verdict.Real ? "HUMAN" : "NOT SURE";
        var ink = v == Verdict.Bot ? Color.FromArgb(255, 186, 84) : v == Verdict.Real ? Color.FromArgb(130, 214, 255) : Color.FromArgb(215, 215, 215);
        until = DateTime.Now.AddMilliseconds(700);
        using (var font = new Font("Trebuchet MS", h * 0.7f, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Pixel))
        {
            int w; using (var g = Graphics.FromHwnd(IntPtr.Zero)) w = (int)g.MeasureString(word, font, 9999, StringFormat.GenericTypographic).Width + (int)(h * 0.95);
            int gap = (int)(12 * u); var pos = new Point(box.Right + gap, box.Top + box.Height / 2 - h / 2);
            if (pos.X + w > game.Right) pos.X = box.Left - gap - w;
            string key = word + h;
            if (Visible && key == drawn && Math.Abs(pos.X - at.X) + Math.Abs(pos.Y - at.Y) < 4 * u) return;
            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    // Same slant and dark backing as Fortnite's own kill box.
                    float s = h * 0.2f; var shape = new[] { new PointF(s, 0), new PointF(w - 1, 0), new PointF(w - 1 - s, h - 1), new PointF(0, h - 1) };
                    using (var b = new SolidBrush(Color.FromArgb(215, 22, 24, 30))) g.FillPolygon(b, shape);
                    using (var b = new SolidBrush(ink)) using (var f = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) g.DrawString(word, font, b, new RectangleF(0, 0, w, h), f);
                }
                Put(bmp, pos);
            }
            drawn = key; at = pos;
        }
        if (!Visible) Show();
        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x13); timer.Start();
    }

    void Put(Bitmap bmp, Point pos)
    {
        var screen = GetDC(IntPtr.Zero); var mem = CreateCompatibleDC(screen); var hb = bmp.GetHbitmap(Color.FromArgb(0)); var old = SelectObject(mem, hb);
        try { var size = bmp.Size; var from = Point.Empty; var b = new Blend { Alpha = 255, Format = 1 }; UpdateLayeredWindow(Handle, screen, ref pos, ref size, mem, ref from, 0, ref b, 2); }
        finally { SelectObject(mem, old); DeleteObject(hb); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
    }
}
