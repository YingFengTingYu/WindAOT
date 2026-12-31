using System;
using WindAOT.Windows;

internal static class Program
{
#if WINDOW_STA
    [STAThread]
#endif
    private static int Main(string[] args)
    {
        WindowsSurface.GetSize(out int width, out int height);
        if (width < 1 || height < 1) return 31;
        int pitch = checked(width * 4);
        byte[] pixels = new byte[checked(height * pitch)];
        for (int frame = 0; frame < 24; ++frame)
        {
            for (int x = 0; x < width; ++x)
            {
                int offset = x * 4;
                pixels[offset] = (byte)(x * 255 / width);
                pixels[offset + 1] = (byte)(frame * 10);
                pixels[offset + 2] = (byte)(255 - x * 255 / width);
                pixels[offset + 3] = 255;
            }
            for (int row = 1; row < height; row *= 2)
                Buffer.BlockCopy(pixels, 0, pixels, pitch * row, pitch * Math.Min(row, height - row));
            WindowsSurface.Present(pixels, pitch);
        }
        Console.WriteLine("PASS 24 Direct3D frames");
#if !WINDOW_STA
        // The AppX capture test samples the last frame while the window's
        // dispatcher continues on its own thread. Normal launches return.
        if (args.Length == 1 && args[0] == "hold")
            System.Threading.Thread.Sleep(30000);
#endif
        return 0;
    }
}
