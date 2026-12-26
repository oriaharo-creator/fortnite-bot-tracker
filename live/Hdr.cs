using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

// Copies the screen when HDR is on. The ordinary Windows copy turns everything brighter than about a third of white
// into pure white there, which hides the kill box. This uses the Windows desktop duplication service instead, the
// same one screen recorders use. It only sees the finished picture on the monitor, never the game itself.
public class HdrScreen : IDisposable
{
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid id, out IntPtr f);
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr sw, int flags, IntPtr levels, int n, int sdk, out IntPtr dev, out int level, out IntPtr ctx);
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint f, out uint p, out uint m);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint f, ref uint p, byte[] pa, ref uint m, byte[] ma, IntPtr t);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] b);

    delegate int EnumFn(IntPtr self, uint i, out IntPtr o);
    delegate int DescFn(IntPtr self, byte[] d);
    delegate int DupFn(IntPtr self, IntPtr dev, uint flags, uint n, int[] formats, out IntPtr dup);
    delegate int AcquireFn(IntPtr self, uint ms, byte[] info, out IntPtr res);
    delegate int ReleaseFn(IntPtr self);
    delegate int TexFn(IntPtr self, int[] desc, IntPtr init, out IntPtr tex);
    delegate int MapFn(IntPtr self, IntPtr res, uint sub, int type, uint flags, byte[] mapped);
    delegate void UnmapFn(IntPtr self, IntPtr res, uint sub);
    delegate void CopyFn(IntPtr self, IntPtr dst, IntPtr src);

    static T Fn<T>(IntPtr o, int slot) where T : class { return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), slot * IntPtr.Size), typeof(T)); }
    static void Check(int hr, string what) { if (hr < 0) throw new Exception(what + " failed (0x" + hr.ToString("X8") + ")"); }
    static IntPtr Ask(IntPtr o, string iid) { var g = new Guid(iid); IntPtr r; return Marshal.QueryInterface(o, ref g, out r) < 0 ? IntPtr.Zero : r; }
    static void Free(ref IntPtr p) { if (p != IntPtr.Zero) Marshal.Release(p); p = IntPtr.Zero; }

    IntPtr dev, ctx, dup, staging, data; int width, height, pitch; bool mapped, have;
    Rectangle screen; readonly byte[] tone = new byte[65536];
    AcquireFn acquire; ReleaseFn releaseFrame; MapFn map; UnmapFn unmap; CopyFn copy;

    HdrScreen() { }

    // Returns null when the monitor showing this point is not in HDR mode.
    public static HdrScreen Open(Point at)
    {
        var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); IntPtr fac; Check(CreateDXGIFactory1(ref id, out fac), "Graphics start");
        try
        {
            IntPtr ad;
            for (uint a = 0; Fn<EnumFn>(fac, 7)(fac, a, out ad) >= 0; a++)
                try
                {
                    IntPtr o;
                    for (uint i = 0; Fn<EnumFn>(ad, 7)(ad, i, out o) >= 0; i++)
                    {
                        IntPtr o6 = Ask(o, "068346e8-aaec-4b84-add7-137f513f77a1");
                        try
                        {
                            if (o6 == IntPtr.Zero) continue;
                            var d = new byte[256]; Check(Fn<DescFn>(o6, 27)(o6, d), "Monitor info");
                            var r = Rectangle.FromLTRB(BitConverter.ToInt32(d, 64), BitConverter.ToInt32(d, 68), BitConverter.ToInt32(d, 72), BitConverter.ToInt32(d, 76));
                            if (!r.Contains(at)) continue;
                            // 12 = HDR10. A rotated monitor would come out sideways, so that one uses the ordinary copy.
                            if (BitConverter.ToInt32(d, 100) != 12 || BitConverter.ToInt32(d, 84) > 1) return null;
                            var s = new HdrScreen { screen = r };
                            try { s.Start(ad, o6, Encoding.Unicode.GetString(d, 0, 64).Split('\0')[0]); } catch { s.Dispose(); throw; }
                            return s;
                        }
                        finally { Free(ref o6); Free(ref o); }
                    }
                }
                finally { Free(ref ad); }
            return null;
        }
        finally { Free(ref fac); }
    }

    void Start(IntPtr adapter, IntPtr output, string name)
    {
        int level; Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out dev, out level, out ctx), "Graphics device");
        Check(Fn<DupFn>(output, 26)(output, dev, 0, 1, new[] { 10 }, out dup), "HDR screen copy"); // 10 = 16-bit float
        acquire = Fn<AcquireFn>(dup, 8); releaseFrame = Fn<ReleaseFn>(dup, 14); map = Fn<MapFn>(ctx, 14); unmap = Fn<UnmapFn>(ctx, 15); copy = Fn<CopyFn>(ctx, 47);
        width = screen.Width; height = screen.Height;
        Check(Fn<TexFn>(dev, 5)(dev, new[] { width, height, 1, 1, 10, 1, 0, 3, 0, 0x20000, 0 }, IntPtr.Zero, out staging), "Picture buffer");
        double white = White(name);
        for (int i = 0; i < 65536; i++)
        {
            int e = i >> 10 & 31, m = i & 1023; double v = e == 0 ? m / 16777216.0 : e == 31 ? 65504 : (1 + m / 1024.0) * Math.Pow(2, e - 15);
            if (i >= 32768) v = 0;
            v = Math.Min(1, v / white);
            tone[i] = (byte)Math.Round(255 * (v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055));
        }
    }

    // How bright Windows shows ordinary white on this monitor, where 1 = 80 nits.
    static double White(string name)
    {
        uint p, m; GetDisplayConfigBufferSizes(2, out p, out m); var pa = new byte[p * 72]; var ma = new byte[m * 64];
        if (QueryDisplayConfig(2, ref p, pa, ref m, ma, IntPtr.Zero) != 0) return 1;
        for (int i = 0; i < p; i++)
        {
            var s = new byte[84]; BitConverter.GetBytes(1).CopyTo(s, 0); BitConverter.GetBytes(84).CopyTo(s, 4); Array.Copy(pa, i * 72, s, 8, 12);
            if (DisplayConfigGetDeviceInfo(s) != 0 || Encoding.Unicode.GetString(s, 20, 64).Split('\0')[0] != name) continue;
            var w = new byte[24]; BitConverter.GetBytes(11).CopyTo(w, 0); BitConverter.GetBytes(24).CopyTo(w, 4); Array.Copy(pa, i * 72 + 20, w, 8, 12);
            if (DisplayConfigGetDeviceInfo(w) == 0) return Math.Max(0.5, BitConverter.ToUInt32(w, 20) / 1000.0);
        }
        return 1;
    }

    // Takes a new picture; later calls to Crop all read from it. Throws when the monitor changed and Open is needed again.
    public void Take()
    {
        if (mapped) { unmap(ctx, staging, 0); mapped = false; }
        for (int tries = 0; ; tries++)
        {
            IntPtr res; var info = new byte[48]; int hr = acquire(dup, 200, info, out res);
            if (hr == unchecked((int)0x887A0027)) { if (have) break; if (tries < 5) continue; throw new Exception("no picture yet"); }
            Check(hr, "HDR screen copy");
            bool fresh = BitConverter.ToInt64(info, 0) != 0;
            if (fresh) { var tex = Ask(res, "6f15aaf2-d208-4e89-9ab4-489535d34f9c"); copy(ctx, staging, tex); Free(ref tex); have = true; }
            Free(ref res); releaseFrame(dup);
            if (fresh || have && tries >= 2) break;
            if (tries > 20) throw new Exception("no picture yet");
        }
        var mp = new byte[16]; Check(map(ctx, staging, 0, 1, 0, mp), "Picture read"); mapped = true;
        data = new IntPtr(BitConverter.ToInt64(mp, 0)); pitch = BitConverter.ToInt32(mp, 8);
    }

    // Part of the last picture in ordinary colours. step 3 keeps every third pixel.
    public Bitmap Crop(Rectangle area, int step)
    {
        area = Rectangle.Intersect(area, screen); area.Offset(-screen.Left, -screen.Top);
        int w = area.Width / step, h = area.Height / step; var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        var src = new short[area.Width * 4]; var dst = new byte[w * 4];
        for (int y = 0; y < h; y++)
        {
            Marshal.Copy(new IntPtr(data.ToInt64() + (long)(area.Top + y * step) * pitch + area.Left * 8), src, 0, src.Length);
            for (int x = 0, s = 0, t = 0; x < w; x++, s += 4 * step, t += 4) { dst[t] = tone[(ushort)src[s + 2]]; dst[t + 1] = tone[(ushort)src[s + 1]]; dst[t + 2] = tone[(ushort)src[s]]; dst[t + 3] = 255; }
            Marshal.Copy(dst, 0, new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), dst.Length);
        }
        bmp.UnlockBits(d); return bmp;
    }

    public void Dispose()
    {
        if (mapped) { unmap(ctx, staging, 0); mapped = false; }
        Free(ref staging); Free(ref dup); Free(ref ctx); Free(ref dev);
    }
}
