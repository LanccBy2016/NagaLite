using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

class RoundIco
{
    static void Main(string[] args)
    {
        string src = args[0], dst = args[1];
        byte[] b = File.ReadAllBytes(src);
        int cnt = BitConverter.ToUInt16(b, 4);
        int off = 6;
        List<byte[]> entries = new List<byte[]>();
        List<int> sizes = new List<int>();
        for (int i = 0; i < cnt; i++)
        {
            int w = b[off];
            int size = BitConverter.ToInt32(b, off + 8);
            int offset = BitConverter.ToInt32(b, off + 12);
            sizes.Add(w == 0 ? 256 : w);
            byte[] e = new byte[size];
            Array.Copy(b, offset, e, 0, size);
            entries.Add(e);
            off += 16;
        }
        using (MemoryStream res = new MemoryStream())
        using (BinaryWriter bw = new BinaryWriter(res))
        {
            bw.Write((short)0); bw.Write((short)1); bw.Write((short)cnt);
            bw.Write(new byte[16 * cnt]);
            for (int i = 0; i < cnt; i++)
            {
                Bitmap bm = Decode(entries[i], sizes[i]);
                Bitmap rd = Round(bm);
                byte[] data = Encode(rd, sizes[i]);
                int pos = (int)res.Position;
                bw.Write(data);
                long end = res.Position;
                res.Position = 6 + i * 16;
                bw.Write((byte)(sizes[i] == 256 ? 0 : sizes[i]));
                bw.Write((byte)(sizes[i] == 256 ? 0 : sizes[i]));
                bw.Write((byte)0); bw.Write((byte)0);
                bw.Write((short)1); bw.Write((short)32);
                bw.Write(data.Length);
                bw.Write(pos);
                res.Position = end;
            }
            bw.Flush();
            File.WriteAllBytes(dst, res.ToArray());
        }
        Console.WriteLine("written " + dst);
    }

    static Bitmap Decode(byte[] data, int size)
    {
        if (data.Length > 8 && data[0] == 0x89 && data[1] == 0x50)
        {
            using (MemoryStream ms = new MemoryStream(data)) return new Bitmap(ms);
        }
        int w = BitConverter.ToInt32(data, 4);
        int h = BitConverter.ToInt32(data, 8) / 2;
        Bitmap bm = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        BitmapData bd = bm.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (int y = 0; y < h; y++)
        {
            int srcRow = 40 + (h - 1 - y) * w * 4;
            Marshal.Copy(data, srcRow, IntPtr.Add(bd.Scan0, y * bd.Stride), w * 4);
        }
        bm.UnlockBits(bd);
        return bm;
    }

    static Bitmap Round(Bitmap src)
    {
        int w = src.Width, h = src.Height;
        Rectangle rect = new Rectangle(0, 0, w, h);
        // 圆角遮罩（抗锯齿）
        Bitmap mask = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(mask))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.Clear(Color.Transparent);
            float r = w * 0.22f;
            using (GraphicsPath p = RoundPath(new RectangleF(0, 0, w, h), r))
            using (SolidBrush br = new SolidBrush(Color.White))
                g.FillPath(br, p);
        }
        Bitmap outBm = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        BitmapData sd = src.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        BitmapData md = mask.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        BitmapData od = outBm.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        int n = Math.Abs(sd.Stride) * h;
        byte[] s = new byte[n], m = new byte[n], o = new byte[n];
        Marshal.Copy(sd.Scan0, s, 0, n);
        Marshal.Copy(md.Scan0, m, 0, n);
        for (int i = 0; i + 3 < n; i += 4)
        {
            int a = (s[i + 3] * m[i + 3]) / 255;
            o[i] = s[i]; o[i + 1] = s[i + 1]; o[i + 2] = s[i + 2]; o[i + 3] = (byte)a;
        }
        Marshal.Copy(o, 0, od.Scan0, n);
        src.UnlockBits(sd); mask.UnlockBits(md); outBm.UnlockBits(od);
        return outBm;
    }

    static GraphicsPath RoundPath(RectangleF r, float rad)
    {
        GraphicsPath p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static byte[] Encode(Bitmap bm, int size)
    {
        int w = bm.Width, h = bm.Height;
        Rectangle rect = new Rectangle(0, 0, w, h);
        BitmapData bd = bm.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int stride = Math.Abs(bd.Stride);
        byte[] px = new byte[stride * h];
        Marshal.Copy(bd.Scan0, px, 0, px.Length);
        bm.UnlockBits(bd);
        if (size == 256)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                bm.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }
        int maskRow = ((w + 31) / 32) * 4;
        byte[] mask = new byte[maskRow * h];
        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter bw = new BinaryWriter(ms))
        {
            bw.Write(40); bw.Write(w); bw.Write(h * 2); bw.Write((short)1); bw.Write((short)32);
            bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
            for (int y = 0; y < h; y++) // bottom-up
                bw.Write(px, (h - 1 - y) * stride, w * 4);
            bw.Write(mask);
            bw.Flush();
            return ms.ToArray();
        }
    }
}
