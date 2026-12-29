using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Compile these shapes to IL only. A managed runtime must never accept
// an integer or part of an integer as an alternate view of a reference.
[StructLayout(LayoutKind.Explicit)]
struct NumericSlot
{
    [FieldOffset(0)] public object? Value;
    [FieldOffset(0)] public nint Number;
}

[StructLayout(LayoutKind.Explicit)]
struct PartialSlot
{
    [FieldOffset(8)] public object? Value;
    [FieldOffset(9)] public byte Part;
}

[StructLayout(LayoutKind.Explicit, Pack = 1)]
struct UnalignedSlot
{
    [FieldOffset(1)] public string? Text;
    [FieldOffset(1)] public object? Value;
}

static class Program
{
    static void Main()
    {
        Console.WriteLine(Unsafe.SizeOf<NumericSlot>());
        Console.WriteLine(Unsafe.SizeOf<PartialSlot>());
        Console.WriteLine(Unsafe.SizeOf<UnalignedSlot>());
    }
}
