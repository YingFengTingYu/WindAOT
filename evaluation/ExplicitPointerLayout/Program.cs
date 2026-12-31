using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Explicit, Size = 12)]
struct NativeRecord
{
    [FieldOffset(0)] public uint Tag;
    [FieldOffset(4)] public nuint Address;
    [FieldOffset(8)] public uint End;
}

[StructLayout(LayoutKind.Explicit, Size = 12)]
struct Root
{
    [FieldOffset(0)] public int Tag;
    [FieldOffset(4)] public object Instance;
    [FieldOffset(8)] public int End;
}

struct Container
{
    public NativeRecord Record;
    public uint After;
}

static class Program
{
    static unsafe int Main()
    {
        if (IntPtr.Size != 4 || sizeof(NativeRecord) != 12 || sizeof(Container) != 16)
            return 1;

        var rows = stackalloc Container[2];
        rows[1].Record = new NativeRecord { Tag = 1, Address = 0x12345678, End = 3 };
        rows[1].After = 4;
        uint* words = (uint*)rows;
        if (words[4] != 1 || words[5] != 0x12345678 || words[6] != 3 || words[7] != 4)
            return 2;

        var roots = new Root[2];
        object value = new object();
        roots[1] = new Root { Tag = 7, Instance = value, End = 9 };
        GC.Collect();
        if (Unsafe.SizeOf<Root>() != 12 || Unsafe.ByteOffset(ref roots[0], ref roots[1]) != 12
            || roots[0].Instance != null || roots[1].Instance != value || roots[1].Tag != 7 || roots[1].End != 9)
            return 3;
        return 100;
    }
}
