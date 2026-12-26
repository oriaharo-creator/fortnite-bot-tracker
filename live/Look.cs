using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using Microsoft.Win32;

public enum Verdict { Bot, Real, Unsure }

// Colours and the two faces, shared by the app and its setup.
class Look
{
    public Color Back, Line, Ink, Soft, Bot, Human;
    public static bool Dark { get { try { return (int)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) == 0; } catch (Exception) { return true; } } }
    public static Look Now()
    {
        return Dark ? new Look { Back = Color.FromArgb(32, 32, 32), Line = Color.FromArgb(56, 56, 56), Ink = Color.FromArgb(243, 243, 243), Soft = Color.FromArgb(170, 170, 170), Bot = Color.FromArgb(255, 183, 94), Human = Color.FromArgb(125, 205, 250) }
            : new Look { Back = Color.FromArgb(250, 250, 250), Line = Color.FromArgb(225, 225, 225), Ink = Color.FromArgb(28, 28, 28), Soft = Color.FromArgb(96, 96, 96), Bot = Color.FromArgb(160, 82, 0), Human = Color.FromArgb(0, 98, 160) };
    }
    public Color Of(Verdict v) { return v == Verdict.Bot ? Bot : v == Verdict.Real ? Human : Soft; }

    // A square robot head or a round face, so the list can be read at a glance.
    public static void Face(Graphics g, RectangleF r, Verdict v, Color c)
    {
        float u = r.Width / 20f; g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(c, 1.7f * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) using (var b = new SolidBrush(c))
        {
            Func<float, float, PointF> p = (x, y) => new PointF(r.X + x * u, r.Y + y * u);
            Action<float, float> dot = (x, y) => g.FillEllipse(b, r.X + (x - 1.4f) * u, r.Y + (y - 1.4f) * u, 2.8f * u, 2.8f * u);
            if (v == Verdict.Bot) { g.DrawRectangle(pen, r.X + 2.5f * u, r.Y + 6 * u, 15 * u, 11.5f * u); g.DrawLine(pen, p(10, 6), p(10, 2.5f)); dot(10, 2.2f); dot(7, 10.5f); dot(13, 10.5f); g.DrawLine(pen, p(7.5f, 14.4f), p(12.5f, 14.4f)); }
            else
            {
                g.DrawEllipse(pen, r.X + 1.5f * u, r.Y + 1.5f * u, 17 * u, 17 * u); dot(7, 8); dot(13, 8);
                if (v == Verdict.Real) g.DrawArc(pen, r.X + 6 * u, r.Y + 7.5f * u, 8 * u, 6.5f * u, 20, 140); else g.DrawLine(pen, p(7, 13.5f), p(13, 13.5f));
            }
        }
    }
}
