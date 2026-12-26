// Draws the app's icon at every size Windows asks for. Only used while building.
using System; using System.Drawing; using System.Drawing.Drawing2D; using System.Drawing.Imaging; using System.IO; using System.Linq;
static class MakeIcon
{
    static byte[] Png(int n)
    {
        using (var b = new Bitmap(n, n, PixelFormat.Format32bppArgb)) using (var g = Graphics.FromImage(b)) using (var m = new MemoryStream())
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; float d = n * 0.42f, e = n - d - 0.5f;
            using (var p = new GraphicsPath()) using (var fill = new SolidBrush(Color.FromArgb(255, 178, 82)))
            { p.AddArc(0, 0, d, d, 180, 90); p.AddArc(e, 0, d, d, 270, 90); p.AddArc(e, e, d, d, 0, 90); p.AddArc(0, e, d, d, 90, 90); p.CloseFigure(); g.FillPath(fill, p); }
            float s = n * 0.72f; Look.Face(g, new RectangleF((n - s) / 2, (n - s) / 2 - n * 0.01f, s, s), Verdict.Bot, Color.FromArgb(38, 30, 22));
            b.Save(m, ImageFormat.Png); return m.ToArray();
        }
    }
    static void Main(string[] a)
    {
        var sizes = new[] { 16, 20, 24, 28, 32, 40, 48, 56, 64, 96, 128, 256 }; var pics = sizes.Select(Png).ToArray();
        using (var w = new BinaryWriter(File.Create(a[0])))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length); int at = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++) { w.Write((byte)(sizes[i] % 256)); w.Write((byte)(sizes[i] % 256)); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write(pics[i].Length); w.Write(at); at += pics[i].Length; }
            foreach (var p in pics) w.Write(p);
        }
    }
}
