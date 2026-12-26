// Name matching, kill-message parsing, screen reading. C# 5 so Windows' built-in compiler can build it.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

public enum Kind { Knock, Kill, Death }

public class NameBook
{
    public string Me = "";
    readonly Dictionary<string, string> bots = new Dictionary<string, string>();
    public int Count { get { return bots.Count; } }

    public static NameBook Load(string path)
    {
        var b = new NameBook();
        foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
        {
            var p = line.Split('\t');
            if (p.Length < 2) continue;
            if (p[0] == "M") b.Me = p[1]; else if (p[0] == "B") b.Add(p[1]);
        }
        return b;
    }

    public void Add(string name) { var k = Key(name); if (k.Length > 0) bots[k] = name; }

    // Folds characters that screen reading commonly confuses (l/I/1, O/0, 5/S, accents, punctuation).
    public static string Key(string s)
    {
        var sb = new StringBuilder();
        foreach (var c0 in s.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c0) == UnicodeCategory.NonSpacingMark) continue;
            if (c0 == '|' || c0 == '!') { sb.Append('i'); continue; }
            var c = char.ToLowerInvariant(c0);
            if (!char.IsLetterOrDigit(c)) continue;
            switch (c)
            {
                case 'l': case '1': c = 'i'; break;
                case '0': c = 'o'; break;
                case '5': c = 's'; break;
                case '8': c = 'b'; break;
                case '2': c = 'z'; break;
                case '6': c = 'g'; break;
                // Fortnite's heavy capitals: H is often read as N, and Y as V.
                case 'h': c = 'n'; break;
                case 'y': c = 'v'; break;
            }
            sb.Append(c);
        }
        return sb.ToString().Replace("rn", "m").Replace("vv", "w");
    }

    public static int Distance(string a, string b, int max)
    {
        if (Math.Abs(a.Length - b.Length) > max) return max + 1;
        var prev = new int[b.Length + 1]; var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i; int best = i;
            for (int j = 1; j <= b.Length; j++)
            {
                cur[j] = Math.Min(Math.Min(cur[j - 1], prev[j]) + 1, prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (cur[j] < best) best = cur[j];
            }
            if (best > max) return max + 1;
            var t = prev; prev = cur; cur = t;
        }
        return Math.Min(prev[b.Length], max + 1);
    }

    public bool IsMe(string text)
    {
        var a = Key(text); var m = Key(Me);
        return m.Length > 0 && Distance(a, m, 4) <= Math.Min(4, m.Length * 3 / 10);
    }

    // Distance to the closest bot name; 99 when nothing is near.
    public int Closest(string text, out string bot)
    {
        var k = Key(text); bot = null;
        if (k.Length == 0) return 99;
        if (bots.TryGetValue(k, out bot)) return 0;
        int best = Math.Max(3, k.Length * 35 / 100) + 1;
        foreach (var e in bots)
        {
            int d = Distance(k, e.Key, best - 1);
            if (d < best) { best = d; bot = e.Value; if (d == 1) break; }
        }
        return bot == null ? 99 : best;
    }

    bool PartOfBot(string key) { return bots.Keys.Any(b => b.StartsWith(key, StringComparison.Ordinal) || b.EndsWith(key, StringComparison.Ordinal)
        || (key.Length >= b.Length + 3 && key.StartsWith(b, StringComparison.Ordinal))); }

    public static bool Hidden(string text) { return Regex.IsMatch(text, @"^\W*an[o0]n[yv]m[o0]us\W*\w{0,5}\W*\w?\W*$", RegexOptions.IgnoreCase) && Regex.IsMatch(text, @"[\d\[\(\{]"); }

    // One small misread is tolerated (two in long names). Near misses beyond that are "unsure", never guessed.
    public Verdict Judge(string text, out string bot)
    {
        int d = Closest(text, out bot); int len = Key(text).Length;
        if (d == 0 || (d == 1 && len >= 7) || (d == 2 && len >= 12)) return Verdict.Bot;
        // Fortnite hides some names as "Anonymous[354]". Bots get these too, so only the replay can tell.
        if (Hidden(text)) { bot = null; return Verdict.Unsure; }
        // Partly hidden or garbled bot names still resemble one, so those are not called real.
        bool near = d <= Math.Max(2, len * 3 / 10) || (len >= 5 && PartOfBot(NameBook.Key(text)));
        bot = null;
        return near || len < 3 ? Verdict.Unsure : Verdict.Real;
    }
}

public class Word { public string Text; public Rectangle Box; }
public class TextLine { public string Text; public Rectangle Box; public List<Word> Words = new List<Word>(); }
// Box is where the label can sit beside: the kill box, or the "ELIMINATED BY" heading.
public class Sighting { public Kind Kind; public string Name; public Rectangle Box; public bool Titled; }

public static class Parser
{
    static readonly Regex EliminatedBy = new Regex(@"[e][l1i|!]{1,2}[mn]?[il1|!]?[mn]?[il1|!]?n?at[eo]d\s*[b8][yv]\b", RegexOptions.IgnoreCase);

    // The end screen: "ELIMINATED BY" with the killer's name in large letters underneath.
    public static Sighting Death(List<TextLine> lines)
    {
        foreach (var head in lines.Where(l => EliminatedBy.IsMatch(l.Text)))
        {
            var words = lines.Where(l => l != head).SelectMany(l => l.Words)
                .Where(w => w.Box.Height > head.Box.Height * 0.8 && w.Box.Top > head.Box.Top + head.Box.Height / 2 && w.Box.Top < head.Box.Bottom + head.Box.Height * 1.5)
                .OrderBy(w => w.Box.Left).ToList();
            if (words.Count == 0) continue;
            // Start under the heading and extend sideways; a wide gap ends the name (the elimination counter follows it).
            int mid = head.Box.Left + head.Box.Width / 2;
            var start = words.OrderBy(w => Math.Max(0, Math.Max(w.Box.Left - mid, mid - w.Box.Right))).First();
            int a = words.IndexOf(start), b = a; double gap = start.Box.Height * 0.55;
            while (a > 0 && words[a].Box.Left - words[a - 1].Box.Right < gap) a--;
            while (b < words.Count - 1 && words[b + 1].Box.Left - words[b].Box.Right < gap) b++;
            var name = string.Join(" ", words.Skip(a).Take(b - a + 1).Select(w => w.Text)).Trim();
            if (NameBook.Key(name).Length > 0) return new Sighting { Kind = Kind.Death, Name = name, Box = head.Box, Titled = true };
        }
        return null;
    }

    public static bool Spectating(List<TextLine> lines) { return lines.Any(l => Regex.IsMatch(l.Text.Replace(" ", ""), "[s5]p[eo][ce]t[ao]t|[ce]tat[il1]n[gq]", RegexOptions.IgnoreCase)); }

    public static bool Alike(string a, string b)
    {
        if (Math.Min(a.Length, b.Length) >= 4 && (a.Contains(b) || b.Contains(a))) return true;
        int max = Math.Max(1, Math.Max(a.Length, b.Length) * 4 / 10);
        return NameBook.Distance(a, b, max) <= max;
    }
}

public class ScreenReader
{
    readonly OcrEngine engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US")) ?? OcrEngine.TryCreateFromUserProfileLanguages();
    public bool Ready { get { return engine != null; } }

    // Fortnite sizes its messages for a 16:9 picture that fits the window, so wide and tall monitors are
    // measured from that instead of from the full width. 1 means 1920x1080.
    static double Unit(Rectangle s) { return Math.Min(s.Width / 1920.0, s.Height / 1080.0); }
    static Rectangle Box(double x, double y, double w, double h) { return new Rectangle((int)x, (int)y, (int)w, (int)h); }

    // Where the end screen names your killer, and where the "SPECTATING: name" label sits.
    public static Rectangle DeathArea(Rectangle s) { double u = Unit(s); return Box(s.Left + s.Width / 2 - 576 * u, s.Bottom - 259 * u, 1056 * u, 184 * u); }
    public static double DeathScale(Rectangle s) { return 1 / Unit(s); }
    public static Rectangle LabelArea(Rectangle s) { double u = Unit(s); return Box(s.Right - 672 * u, s.Top, 672 * u, 54 * u); }

    // Where the "ELIMINATION!" banner appears: low centre, name in a dark box with pink-red ends.
    public static Rectangle BannerArea(Rectangle s) { double u = Unit(s); return Box(s.Left + s.Width / 2 - 307 * u, s.Top + s.Height * 0.66, 614 * u, s.Height * 0.2); }
    public static double BannerScale(Rectangle s) { return 2 / Unit(s); }

    // Finds the box by its coloured ends, then reads only the name inside it. The picture must be at BannerScale.
    // Blurred edges, common below 4K, get a second, more forgiving look.
    public Sighting ReadBanner(Bitmap bmp) { return ReadBanner(bmp, 0) ?? ReadBanner(bmp, 35); }

    Sighting ReadBanner(Bitmap bmp, int give)
    {
        int w = bmp.Width, h = bmp.Height, cx = w / 2;
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var px = new byte[data.Stride * h]; int stride = data.Stride;
        Marshal.Copy(data.Scan0, px, 0, px.Length); bmp.UnlockBits(data);
        Func<int, int, bool> pink = (x, y) => { int i = y * stride + x * 4; int red = px[i + 2], gr = px[i + 1], bl = px[i]; return red > 170 - give && red - gr > 80 - give && red - bl > 65 - give && bl > gr - 6 - give / 6; };

        // Inside the box: a dark, slightly see-through panel with white letters. So no strong bright colour, and enough dark.
        Func<int, int, int, bool> panel = (y, x0, x1) =>
        {
            int n = 0, ok = 0, d = 0;
            for (int x = x0; x < x1; x += 4)
            {
                int i = y * stride + x * 4, hi = Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])), lo = Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
                n++; if (hi < 110 || hi - lo < 50) ok++; if (hi < 110) d++;
            }
            return n > 0 && ok * 100 / n >= 70 && d * 100 / n >= 10;
        };

        // The box is a run of rows that are dark around the middle; pink must close it off on both sides.
        Rectangle best = Rectangle.Empty; int bestPink = 0;
        for (int y = 10; y < h - 10; y += 3)
        {
            int left = -1, right = -1;
            for (int x = cx + 60; x < w - 4; x++) if (pink(x, y) && pink(x + 3, y)) { right = x; break; }
            if (right < 0) continue;
            // The box is symmetric, so the left end must mirror the right one. This skips the player picture.
            int mirror = 2 * cx - right;
            for (int x = Math.Min(cx - 60, mirror + 30); x > Math.Max(4, mirror - 30); x--) if (pink(x, y) && pink(x - 3, y)) { left = x; if (x <= mirror + 8) break; }
            if (left < 0) continue;
            if (!panel(y, left + 70, right - 14)) continue;
            // Grow this row up and down while the ends stay pink and the inside stays dark.
            int top = y, bottom = y, hits = 0;
            Func<int, bool> row = yy => { int p = 0; for (int x = Math.Max(0, left - 14); x <= left + 14; x += 2) if (pink(x, yy)) p++; int q = 0; for (int x = right - 14; x <= Math.Min(w - 1, right + 14); x += 2) if (pink(x, yy)) q++; if (p == 0 || q == 0) return false; hits += p + q; return panel(yy, left + 70, right - 14); };
            for (int yy = y - 1, miss = 0; yy >= 0 && miss < 7; yy--) if (row(yy)) { top = yy; miss = 0; } else miss++;
            for (int yy = y + 1, miss = 0; yy < h && miss < 7; yy++) if (row(yy)) { bottom = yy; miss = 0; } else miss++;
            if (bottom - top >= 26 && bottom - top <= 110 && hits > bestPink) { bestPink = hits; best = Rectangle.FromLTRB(left, top, right, bottom); }
        }
        if (best.IsEmpty) return null;

        // Leave out the player picture at the left end of the box.
        var name = Rectangle.FromLTRB(best.Left + 56, best.Top, best.Right - 2, best.Bottom);
        if (name.Width < 30) return null;
        string text = Join(Crop(bmp, name, true));
        // A kill box is never this wide; item pickup cards are.
        if (best.Width > 900) return null;
        // Every kill box has a small red skull on the middle of its top edge.
        int skull = 0; for (int y = Math.Max(0, best.Top - 34); y < best.Top + 24; y += 2) for (int x = cx - 26; x <= cx + 26; x += 2) if (pink(x, y)) skull++;
        var title = Rectangle.Intersect(new Rectangle(0, 0, w, h), new Rectangle(cx - 200, best.Top - 70, 400, 74));
        string head = title.Height > 20 ? Join(Crop(bmp, title, false)) : "";
        if (Regex.IsMatch(head, "assist", RegexOptions.IgnoreCase)) return null;
        text = Regex.Replace(text, @"^[^\p{L}\p{N}]+|\s+$", "");
        // Small text sometimes comes back as spaced-out letters.
        var bits = text.Split(' '); if (bits.Length > 3 && bits.Count(b => b.Length <= 2) * 3 >= bits.Length * 2) text = string.Concat(bits);
        if (text.Length == 0) return null;
        return new Sighting { Kind = Regex.IsMatch(head, "kn[o0]c|d[o0]wn", RegexOptions.IgnoreCase) ? Kind.Knock : Kind.Kill, Name = text, Box = best, Titled = skull >= 40 };
    }

    static string Join(List<TextLine> l) { return string.Join(" ", l.OrderBy(x => x.Box.Left).Select(x => x.Text)); }

    // Enlarges a small piece and gives it a margin, which the text recogniser needs.
    List<TextLine> Crop(Bitmap src, Rectangle r, bool whiten)
    {
        const int pad = 40;
        using (var b = new Bitmap(r.Width * 2 + pad * 2, r.Height * 2 + pad * 2, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(b))
            {
                g.Clear(Color.FromArgb(30, 30, 30)); g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, new Rectangle(pad, pad, r.Width * 2, r.Height * 2), r, GraphicsUnit.Pixel);
            }
            return Read(b, Point.Empty, 1, whiten);
        }
    }

    public List<TextLine> Read(Bitmap bmp, Point origin, double scale, bool whiten)
    {
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var bytes = new byte[data.Stride * bmp.Height];
        Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
        bmp.UnlockBits(data);
        for (int i = 0; i < bytes.Length; i += 4)
        {
            if (whiten)
            {
                // Keep near-white text, turn everything else plain: black letters on white.
                int m = Math.Min(bytes[i], Math.Min(bytes[i + 1], bytes[i + 2]));
                int v = 255 - Math.Max(0, Math.Min(255, (m - 150) * 255 / 80));
                bytes[i] = bytes[i + 1] = bytes[i + 2] = (byte)v;
            }
            bytes[i + 3] = 255;
        }
        var lines = new List<TextLine>();
        using (var sb = SoftwareBitmap.CreateCopyFromBuffer(Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(bytes), BitmapPixelFormat.Bgra8, bmp.Width, bmp.Height, BitmapAlphaMode.Premultiplied))
        {
            var op = engine.RecognizeAsync(sb);
            while (op.Status == Windows.Foundation.AsyncStatus.Started) Thread.Sleep(2);
            var res = op.GetResults();
            foreach (var l in res.Lines)
            {
                double x0 = 1e9, y0 = 1e9, x1 = 0, y1 = 0; var words = new List<Word>();
                foreach (var w in l.Words)
                {
                    var r = w.BoundingRect;
                    x0 = Math.Min(x0, r.X); y0 = Math.Min(y0, r.Y); x1 = Math.Max(x1, r.Right); y1 = Math.Max(y1, r.Bottom);
                    words.Add(new Word { Text = w.Text, Box = new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height) });
                }
                lines.Add(new TextLine { Text = l.Text, Words = words, Box = new Rectangle(origin.X + (int)(x0 / scale), origin.Y + (int)(y0 / scale), (int)((x1 - x0) / scale), (int)((y1 - y0) / scale)) });
            }
        }
        return lines;
    }
}

// Combines several reads of the same message into one event, so one bad read cannot decide the answer.
public class Event
{
    public Kind Kind; public DateTime At, LastSeen; public bool Killed, Settled, Titled; public Rectangle Box;
    public List<string> Reads = new List<string>();
    public Verdict Verdict = Verdict.Unsure; public string Name = "";
}

public class Tracker
{
    public NameBook Book;
    public readonly List<Event> Events = new List<Event>();
    public Tracker(NameBook book) { Book = book; }

    // Hides one-off garbled scraps that appeared alongside a clearly read message.
    public List<Event> Visible()
    {
        // A box only counts when its skull was seen, or it holds a known bot name.
        return Events.Where(e => (e.Titled || e.Verdict == Verdict.Bot) && (e.Settled || e.Reads.Count > 2 || !Events.Any(x => x != e && x.Settled && (x.Kind == Kind.Death) == (e.Kind == Kind.Death)
            && e.At >= x.At.AddSeconds(-4) && e.At <= x.LastSeen.AddSeconds(4)))).ToList();
    }

    // Returns the events that changed.
    public List<Event> Feed(List<Sighting> sightings, DateTime now)
    {
        var changed = new List<Event>();
        foreach (var s in sightings)
        {
            bool death = s.Kind == Kind.Death;
            var e = Events.LastOrDefault(x => (x.Kind == Kind.Death) == death && (now - x.LastSeen).TotalSeconds < (death ? 15 : 60) && Same(x, s.Name));
            // A scrap of a name right after a full read is the same message fading, not a new player.
            if (e == null && NameBook.Key(s.Name).Length < 4)
            {
                if (Events.Any(x => (x.Kind == Kind.Death) == death && (now - x.LastSeen).TotalSeconds < 8)) continue;
            }
            if (e == null)
            {
                e = new Event { Kind = s.Kind, At = now };
                Events.Add(e);
            }
            e.LastSeen = now; e.Box = s.Box; if (s.Titled) e.Titled = true;
            if (s.Kind == Kind.Kill && !e.Killed) { e.Killed = true; e.Kind = Kind.Kill; if (!changed.Contains(e)) changed.Add(e); }
            if (e.Reads.Count < 40) e.Reads.Add(s.Name);
            var oldV = e.Verdict; var oldN = e.Name; var oldS = e.Settled;
            Decide(e);
            if ((oldV != e.Verdict || oldN != e.Name || oldS != e.Settled) && !changed.Contains(e)) changed.Add(e);
        }
        return changed;
    }

    bool Same(Event e, string name)
    {
        var k = NameBook.Key(name);
        string bot; if (Book.Judge(name, out bot) == Verdict.Bot && bot == e.Name) return true;
        return e.Reads.Any(r => Parser.Alike(NameBook.Key(r), k));
    }

    void Decide(Event e)
    {
        // A read that lands on a known bot name is strong evidence: real names essentially never do.
        var judged = e.Reads.Select(r => { string b; var v = Book.Judge(r, out b); return new { r, v, b }; }).ToList();
        var bot = judged.Where(j => j.v == Verdict.Bot).GroupBy(j => j.b).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (bot != null) { e.Verdict = Verdict.Bot; e.Name = bot.Key; e.Settled = true; return; }
        // Real needs two frames that read (almost) the same name; garbled reads differ from frame to frame.
        var top = judged.GroupBy(j => NameBook.Key(j.r)).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key.Length).First();
        e.Name = top.First().r;
        int slip = top.Key.Length >= 10 ? 2 : top.Key.Length >= 6 ? 1 : 0;
        int agree = judged.Count(j => j.v == Verdict.Real && NameBook.Distance(NameBook.Key(j.r), top.Key, slip) <= slip);
        int near = judged.Count(j => j.v == Verdict.Unsure);
        e.Settled = agree >= 2 && top.First().v == Verdict.Real && agree > near;
        e.Verdict = e.Settled ? Verdict.Real : Verdict.Unsure;
    }
}
