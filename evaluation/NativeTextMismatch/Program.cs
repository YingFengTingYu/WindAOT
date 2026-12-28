using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct Inner { public string? Text; }

[StructLayout(LayoutKind.Sequential)]
struct Nested { public Inner Value; }

[StructLayout(LayoutKind.Sequential)]
struct NonBlittableArray
{
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2)]
    public Inner[]? Items;
}

[StructLayout(LayoutKind.Explicit, Size = 16, CharSet = CharSet.Unicode)]
struct OffsetText
{
    [FieldOffset(8)] public string? Text;
}

[StructLayout(LayoutKind.Sequential)]
struct OwnedBStr
{
    [MarshalAs(UnmanagedType.BStr)] public string? Label;
}

[StructLayout(LayoutKind.Sequential)]
struct Box<T> { public T Value; }

static class Program
{
    // Conversion probes only. These methods may never expose a managed reference as native bytes.
    static void WriteNested() => Marshal.StructureToPtr(new Nested(), 0, false);
    static void ReadNested() => _ = Marshal.PtrToStructure<Nested>(0);
    static void DestroyNested() => Marshal.DestroyStructure<Nested>(0);
    static void ArrayField() => Marshal.StructureToPtr(new NonBlittableArray(), 0, false);
    static void Explicit() => _ = Marshal.PtrToStructure<OffsetText>(0);
    static void DifferentAllocator() => Marshal.StructureToPtr(new OwnedBStr(), 0, false);
    static void Generic() => Marshal.StructureToPtr(new Box<string>(), 0, false);
    static void Main()
    {
        WriteNested();
        ReadNested();
        DestroyNested();
        ArrayField();
        Explicit();
        DifferentAllocator();
        Generic();
    }
}
