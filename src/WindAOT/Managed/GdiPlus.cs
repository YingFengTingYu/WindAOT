using System.Drawing;
using System.Runtime.InteropServices;

namespace WindAOT.Managed.Drawing;

// The converter only reads these signatures. Calls into GDI+ are emitted by
// the same Windows importer used for application P/Invoke methods.
internal static class GdiPlus
{
    private const string Library = "gdiplus.dll";

    [StructLayout(LayoutKind.Sequential)]
    internal struct StartupInput
    {
        internal uint Version;
        internal nint Callback;
        internal int SuppressBackgroundThread, SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LockData
    {
        internal int Width, Height, Stride;
        internal PixelFormat Format;
        internal nint Scan0, Reserved;
    }

    internal static void Check(int status)
    {
        switch (status)
        {
            case 0: return;
            case 2: throw new ArgumentException();
            case 3: throw new OutOfMemoryException();
            case 4: case 8: throw new InvalidOperationException();
            case 6: throw new NotImplementedException();
            case 11: throw new OverflowException();
            case 12: throw new FileNotFoundException();
            case 13: throw new UnauthorizedAccessException();
            default: throw new ExternalException("GDI+ operation failed.");
        }
    }

    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdiplusStartup(out nuint token, ref StartupInput input, nint output);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern void GdiplusShutdown(nuint token);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, PixelFormat format,
        nint scan0, out nint bitmap);
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int GdipCreateBitmapFromFile(string path, out nint bitmap);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdipDisposeImage(nint image);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdipGetImageWidth(nint image, out int width);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdipGetImageHeight(nint image, out int height);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdipGetImagePixelFormat(nint image, out PixelFormat format);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdipBitmapLockBits(nint bitmap, ref Rectangle area, ImageLockMode mode,
        PixelFormat format, ref LockData data);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdipBitmapUnlockBits(nint bitmap, ref LockData data);
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int GdipSaveImageToFile(nint bitmap, string path, ref Guid encoder, nint parameters);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdipGetImageGraphicsContext(nint bitmap, out nint graphics);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdipDeleteGraphics(nint graphics);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdipGetDC(nint graphics, out nint hdc);
    [DllImport(Library, ExactSpelling = true)]
    internal static extern int GdipReleaseDC(nint graphics, nint hdc);
}
