using System.Drawing;
using System.Runtime.InteropServices;
using static WindAOT.Managed.Drawing.GdiPlus;

namespace WindAOT.Managed.Drawing;

internal enum PixelFormat { Format32bppArgb = 0x26200a }
internal enum ImageLockMode { ReadOnly = 1, WriteOnly = 2, ReadWrite = 3 }

internal sealed class ImageFormat
{
    internal Guid Encoder { get; }
    public Guid Guid { get; }

    private ImageFormat(string id, string encoder)
    {
        Guid = new Guid(id);
        Encoder = new Guid(encoder);
    }

    public static ImageFormat Png { get; } = new("b96b3caf-0728-11d3-9d7b-0000f81ef32e", "557cf406-1a04-11d3-9a73-0000f81ef32e");
    public static ImageFormat Bmp { get; } = new("b96b3cab-0728-11d3-9d7b-0000f81ef32e", "557cf400-1a04-11d3-9a73-0000f81ef32e");
    public static ImageFormat Jpeg { get; } = new("b96b3cae-0728-11d3-9d7b-0000f81ef32e", "557cf401-1a04-11d3-9a73-0000f81ef32e");
    public static ImageFormat Gif { get; } = new("b96b3cb0-0728-11d3-9d7b-0000f81ef32e", "557cf402-1a04-11d3-9a73-0000f81ef32e");
    public static ImageFormat Tiff { get; } = new("b96b3cb1-0728-11d3-9d7b-0000f81ef32e", "557cf405-1a04-11d3-9a73-0000f81ef32e");
}

internal sealed class BitmapData
{
    internal LockData Data;
    internal ImageHandle? Owner;
    public int Width => Data.Width;
    public int Height => Data.Height;
    public int Stride => Data.Stride;
    public PixelFormat PixelFormat => Data.Format;
    public nint Scan0 => Data.Scan0;
}

// A graphics context borrows a reference to this handle. Its image and GDI+
// token must outlive both handles, even when disposal occurs in reverse order.
internal sealed class ImageHandle : SafeHandle
{
    private readonly nuint token;
    internal BitmapData? Locked;

    internal ImageHandle(int width, int height, PixelFormat format, string? file) : base(0, true)
    {
        var options = new StartupInput { Version = 1, SuppressExternalCodecs = 1 };
        Check(GdiplusStartup(out token, ref options, 0));
        try
        {
            nint bitmap;
            if (file != null) Check(GdipCreateBitmapFromFile(file, out bitmap));
            else Check(GdipCreateBitmapFromScan0(width, height, 0, format, 0, out bitmap));
            SetHandle(bitmap);
        }
        catch
        {
            GdiplusShutdown(token);
            throw;
        }
    }

    public override bool IsInvalid => DangerousGetHandle() == 0;
    internal nint Value => IsClosed ? throw new ArgumentException() : DangerousGetHandle();

    protected override bool ReleaseHandle()
    {
        nint image = DangerousGetHandle();
        if (Locked != null)
        {
            GdipBitmapUnlockBits(image, ref Locked.Data);
            Locked.Owner = null;
            Locked = null;
        }
        int status = GdipDisposeImage(image);
        GdiplusShutdown(token);
        return status == 0;
    }
}

internal abstract class Image : IDisposable
{
    internal readonly ImageHandle Handle;
    private bool disposed;

    protected Image(ImageHandle handle) => Handle = handle;
    internal nint Value => disposed ? throw new ArgumentException() : Handle.Value;
    public int Width { get { lock (Handle) { Check(GdipGetImageWidth(Value, out int width)); return width; } } }
    public int Height { get { lock (Handle) { Check(GdipGetImageHeight(Value, out int height)); return height; } } }
    public Size Size => new(Width, Height);
    public PixelFormat PixelFormat
    {
        get { lock (Handle) { Check(GdipGetImagePixelFormat(Value, out var format)); return format; } }
    }

    public void Save(string filename, ImageFormat format)
    {
        ArgumentNullException.ThrowIfNull(filename);
        ArgumentNullException.ThrowIfNull(format);
        string path = Path.GetFullPath(filename);
        var encoder = format.Encoder;
        lock (Handle) Check(GdipSaveImageToFile(Value, path, ref encoder, 0));
    }

    public void Dispose()
    {
        lock (Handle)
        {
            disposed = true;
            Handle.Dispose();
        }
    }
}

internal sealed class Bitmap : Image
{
    public Bitmap(int width, int height) : this(width, height, PixelFormat.Format32bppArgb) { }
    public Bitmap(int width, int height, PixelFormat format) : base(new ImageHandle(width, height, format, null)) { }
    public Bitmap(string file) : base(new ImageHandle(0, 0, 0, Path.GetFullPath(file))) { }

    public BitmapData LockBits(Rectangle rect, ImageLockMode flags, PixelFormat format)
    {
        if (flags is < ImageLockMode.ReadOnly or > ImageLockMode.ReadWrite) throw new ArgumentException();
        var result = new BitmapData();
        lock (Handle)
        {
            if (Handle.Locked != null) throw new InvalidOperationException();
            Check(GdipBitmapLockBits(Value, ref rect, flags, format, ref result.Data));
            Handle.Locked = result;
            result.Owner = Handle;
        }
        return result;
    }

    public void UnlockBits(BitmapData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        lock (Handle)
        {
            if (Handle.Locked != data || data.Owner != Handle) throw new ArgumentException();
            Check(GdipBitmapUnlockBits(Value, ref data.Data));
            data.Owner = null;
            Handle.Locked = null;
        }
    }
}

internal sealed class Graphics : IDisposable
{
    private sealed class Context : SafeHandle
    {
        private readonly ImageHandle owner;
        internal nint Device;

        internal Context(Image image) : base(0, true)
        {
            owner = image.Handle;
            bool retained = false;
            try
            {
                lock (owner)
                {
                    owner.DangerousAddRef(ref retained);
                    Check(GdipGetImageGraphicsContext(image.Value, out nint context));
                    SetHandle(context);
                }
            }
            catch
            {
                if (retained) owner.DangerousRelease();
                throw;
            }
        }

        public override bool IsInvalid => DangerousGetHandle() == 0;
        internal nint Value => IsClosed ? throw new ArgumentException() : DangerousGetHandle();
        protected override bool ReleaseHandle()
        {
            nint context = DangerousGetHandle();
            if (Device != 0) GdipReleaseDC(context, Device);
            int status = GdipDeleteGraphics(context);
            owner.DangerousRelease();
            return status == 0;
        }
    }

    private readonly Context context;
    private Graphics(Image image) => context = new Context(image);
    public static Graphics FromImage(Image image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return new Graphics(image);
    }

    public nint GetHdc()
    {
        lock (context)
        {
            if (context.Device != 0) throw new InvalidOperationException();
            Check(GdipGetDC(context.Value, out nint dc));
            context.Device = dc;
            return dc;
        }
    }

    public void ReleaseHdc() => ReleaseHdc(context.Device);
    public void ReleaseHdc(nint hdc)
    {
        lock (context)
        {
            if (hdc == 0 || hdc != context.Device) throw new ArgumentException();
            Check(GdipReleaseDC(context.Value, hdc));
            context.Device = 0;
        }
    }

    public void Dispose() { lock (context) context.Dispose(); }
}
