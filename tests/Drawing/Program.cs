using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

static class Program
{
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern uint SetPixel(nint dc, int x, int y, uint color);

    private static int[] Read(Bitmap bitmap)
    {
        var bytes = new int[bitmap.Width * bitmap.Height];
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            GC.Collect();
            if (data.Height != bitmap.Height || data.Width != bitmap.Width ||
                data.Scan0 == 0 || Math.Abs(data.Stride) < data.Width * 4 ||
                data.PixelFormat != PixelFormat.Format32bppArgb) throw new Exception("Bad bitmap layout.");
            for (int y = 0; y < data.Height; ++y)
                Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * data.Width, data.Width);
        }
        finally { bitmap.UnlockBits(data); }
        return bytes;
    }

    private static void Main()
    {
        const int w = 7, h = 5;
        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        Console.WriteLine(bitmap.Width * bitmap.Height);
        Console.WriteLine(bitmap.PixelFormat == PixelFormat.Format32bppRgb);
        int[] pixels = new int[w * h];
        for (int i = 0; i < pixels.Length; ++i)
            pixels[i] = unchecked((int)0xff001122) + i * 0x010203;
        var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try
        {
            for (int y = 0; y < h; ++y)
                Marshal.Copy(pixels, y * w, data.Scan0 + y * data.Stride, w);
            try { bitmap.LockBits(new Rectangle(0, 0, 1, 1), ImageLockMode.ReadOnly, bitmap.PixelFormat); }
            catch (InvalidOperationException) { Console.WriteLine("busy"); }
        }
        finally { bitmap.UnlockBits(data); }

        using (var g = Graphics.FromImage(bitmap))
        {
            nint dc = g.GetHdc();
            try
            {
                GC.Collect();
                Console.WriteLine(SetPixel(dc, 3, 2, 0x00cc8844u) == 0x00cc8844u);
            }
            finally { g.ReleaseHdc(dc); }
            Console.WriteLine(g.GetHdc() != 0);
            g.ReleaseHdc();
        }
        pixels[2 * w + 3] = unchecked((int)0xff4488cc);
        Console.WriteLine(Read(bitmap).SequenceEqual(pixels));

        string path = Path.Combine(Path.GetTempPath(), "WindAOT 位图 " + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            bitmap.Save(path, ImageFormat.Png);
            byte[] signature = File.ReadAllBytes(path);
            Console.WriteLine(signature[0] == 137 && signature[1] == 80 && signature[2] == 78 && signature[3] == 71);
            using var copy = new Bitmap(path);
            Console.WriteLine(Read(copy).SequenceEqual(pixels));
        }
        finally { File.Delete(path); }

        using var odd = new Bitmap(5, 3, PixelFormat.Format24bppRgb);
        var padded = odd.LockBits(new Rectangle(Point.Empty, odd.Size), ImageLockMode.ReadWrite, odd.PixelFormat);
        Console.WriteLine(padded.Stride);
        odd.UnlockBits(padded);
        odd.Dispose();
        try { Console.WriteLine(odd.Width); }
        catch (ArgumentException) { Console.WriteLine("disposed"); }
        try { using var empty = new Bitmap(0, 2); }
        catch (ArgumentException) { Console.WriteLine("dimensions"); }
        for (int i = 0; i < 12; ++i)
        {
            using var n = new Bitmap(2, 2);
            using var g = Graphics.FromImage(n);
            if (g.GetHdc() == 0) throw new Exception("No memory DC.");
            g.ReleaseHdc();
            GC.Collect();
        }
        Console.WriteLine("ok");
    }
}
