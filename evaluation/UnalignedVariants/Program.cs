using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

[StructLayout(LayoutKind.Sequential)]
struct Coordinates
{
    public double X, Y;
    public long Bits;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Bump() => Y += 0.5;
}

[StructLayout(LayoutKind.Sequential)]
struct WideRow
{
    public byte Start;
    public ulong Bits;
    public decimal Amount;
    public DateTime Stamp;
    public byte End;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
struct PackedNumbers
{
    public byte Start;
    public double Value;
    public long Bits;
}

[StructLayout(LayoutKind.Explicit)]
struct OffsetOnly
{
    [FieldOffset(0)] public int Tag;
    [FieldOffset(4)] public long Bits;
}

[StructLayout(LayoutKind.Sequential)]
struct Outer
{
    public byte Start;
    public OffsetOnly Inner;
    public byte End;
}

[StructLayout(LayoutKind.Explicit)]
struct Variant
{
    [FieldOffset(0)] public int Tag;
    [FieldOffset(4)] public double Number;
    [FieldOffset(4)] public long Integer;
    [FieldOffset(4)] public Coordinates Position;
    [FieldOffset(4)] public Matrix4x4 Matrix;
}

static class Program
{
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Replace(ref double value) => value = -0.125;

    static void Main()
    {
        ReferenceVariants.Check();
        // The managed extent model uses eight-byte alignment for a wide
        // field, but a declared pack still takes precedence.
        WideRow row = default;
        Check(Unsafe.SizeOf<WideRow>() == 48 &&
            Unsafe.ByteOffset(ref row.Start, ref Unsafe.As<ulong, byte>(ref row.Bits)) == 8 &&
            Unsafe.ByteOffset(ref row.Start, ref Unsafe.As<decimal, byte>(ref row.Amount)) == 16 &&
            Unsafe.ByteOffset(ref row.Start, ref Unsafe.As<DateTime, byte>(ref row.Stamp)) == 32 &&
            Unsafe.ByteOffset(ref row.Start, ref row.End) == 40, "managed alignment");
        PackedNumbers packed = default;
        Check(Unsafe.SizeOf<PackedNumbers>() == 20 &&
            Unsafe.ByteOffset(ref packed.Start, ref Unsafe.As<double, byte>(ref packed.Value)) == 4 &&
            Unsafe.ByteOffset(ref packed.Start, ref Unsafe.As<long, byte>(ref packed.Bits)) == 12, "declared pack");

        // A field at offset four still contributes its natural alignment
        // when the explicit struct itself is embedded in another type.
        Outer outer = default;
        Check(Unsafe.SizeOf<OffsetOnly>() == 16 && Unsafe.SizeOf<Outer>() == 32 &&
            Unsafe.ByteOffset(ref outer.Start, ref Unsafe.As<OffsetOnly, byte>(ref outer.Inner)) == 8 &&
            Unsafe.ByteOffset(ref outer.Start, ref Unsafe.As<long, byte>(ref outer.Inner.Bits)) == 12,
            "nested explicit alignment");

        var data = new Variant[5];
        Check(Unsafe.SizeOf<Variant>() == 72 && Marshal.SizeOf<Variant>() == 72, "size");
        Check(Marshal.OffsetOf<Variant>("Position") == 4, "offset");
        data[0].Tag = 41;
        data[2].Tag = 43;
        ref var item = ref data[1];
        item.Tag = 42;
        item.Position = new Coordinates { X = 1.75, Y = -20.0, Bits = 0x1234567876543210 };
        Check(item.Number == 1.75 && item.Integer == BitConverter.DoubleToInt64Bits(1.75), "overlap");
        item.Position.Bump();
        Check(item.Position.Y == -19.5 && item.Position.Bits == 0x1234567876543210, "member");
        Replace(ref item.Number);
        Check(item.Position.X == -0.125, "reference");
        item.Matrix = Matrix4x4.Identity;
        Check(item.Matrix.M44 == 1f && item.Matrix.M41 == 0f, "matrix");
        data[3] = item;
        Check(data[0].Tag == 41 && data[2].Tag == 43 && data[3].Tag == 42 && data[4].Tag == 0, "array stride");
        Console.WriteLine("Unaligned variant passed");
    }
}
