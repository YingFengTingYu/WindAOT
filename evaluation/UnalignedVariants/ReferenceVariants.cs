using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

static class ReferenceVariants
{
    interface IFirst { int Read(); }
    interface ISecond { int Twice(); }
    sealed class Pair(int value) : IFirst, ISecond
    {
        public int Read() => value;
        public int Twice() => value * 2;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct Slot
    {
        [FieldOffset(0)] public IFirst? First;
        [FieldOffset(0)] public ISecond? Second;
        [FieldOffset(0)] public object? Value;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct Tagged
    {
        [FieldOffset(0)] public int Tag;
        [FieldOffset(8)] public object? Value;
        [FieldOffset(8)] public string? Text;
        [FieldOffset(8)] public int[]? Numbers;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Set(ref IFirst? slot, int value) => slot = new Pair(value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Read(Slot slot) => slot.Second!.Twice() + slot.First!.Read();

    public static void Check()
    {
        if (Unsafe.SizeOf<Slot>() != IntPtr.Size || Unsafe.SizeOf<Tagged>() != 8 + IntPtr.Size
            || !RuntimeHelpers.IsReferenceOrContainsReferences<Slot>())
            throw new Exception("reference layout");

        Slot[] data = new Slot[3];
        Set(ref data[1].First, 37);
        GC.Collect();
        if (Read(data[1]) != 111 || !ReferenceEquals(data[1].First, data[1].Second)
            || data[0].Value != null || data[2].Value != null)
            throw new Exception("reference union");
        data[1].Second = null;
        if (data[1].Value != null) throw new Exception("clear reference");

        Tagged tag = new() { Tag = 7, Text = new string('a', 5) };
        if (!ReferenceEquals(tag.Text, tag.Value)) throw new Exception("string slot");
        var copy = tag;
        tag.Numbers = [3, 5, 7];
        if (tag.Tag != 7 || !ReferenceEquals(tag.Numbers, tag.Value)
            || ((int[])tag.Value!)[1] != 5 || copy.Text != "aaaaa")
            throw new Exception("offset reference");
        tag.Value = null;
        if (tag.Numbers != null || tag.Text != null) throw new Exception("clear offset reference");
    }
}
