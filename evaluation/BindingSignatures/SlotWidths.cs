using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BindingSignatures;

internal static class SlotWidths
{
    private struct Payload
    {
        public object? Reference;
        public long Number;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Bytes { public byte A, B, C, D; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Narrow(short argument)
    {
        Unsafe.As<short, ushort>(ref argument) = 0x1234;
        return argument;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static uint First(Span<uint> words) => words[0];

    // Instantiate both branches with the same IL. Only the matching write is
    // ever legal, while forming an unused or transient wide view is harmless.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T Select<T>(object value, bool wide)
    {
        Unsafe.SkipInit(out T result);
        if (wide)
            Unsafe.As<T, Payload>(ref result) = new Payload { Reference = value, Number = 19 };
        else
            Unsafe.As<T, object>(ref result) = value;
        return result;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe void Copy(int source, uint bytes)
    {
        int dest = 0;
        Unsafe.CopyBlockUnaligned(Unsafe.AsPointer(ref dest), Unsafe.AsPointer(ref source), bytes);
        if (dest != source || Unsafe.Read<int>(Unsafe.AsPointer(ref dest)) != source)
            throw new Exception("Failed same-width copy");
        Unsafe.InitBlock(ref Unsafe.As<int, byte>(ref dest), 0x33, bytes);
        if (dest != 0x33333333) throw new Exception("Wrong initialization width");
        Unsafe.Write(Unsafe.AsPointer(ref dest), 123);
        if (Unsafe.AsRef<int>(Unsafe.AsPointer(ref dest)) != 123) throw new Exception("Wrong pointer view");
    }

    public static void Verify()
    {
        var token = new object();
        var wide = Select<Payload>(token, true);
        var narrow = Select<object>(token, false);
        GC.Collect();
        if (wide.Reference != token || wide.Number != 19 || narrow != token)
            throw new Exception("Changed generic storage");
        int value = 42;
        if (Unsafe.As<long, int>(ref Unsafe.As<int, long>(ref value)) != 42)
            throw new Exception("View creation unexpectedly changed a value");
        ref int view = ref Unsafe.As<byte, int>(ref Unsafe.As<int, byte>(ref value));
        if (Interlocked.CompareExchange(ref view, 17, 42) != 42 || Volatile.Read(ref value) != 17)
            throw new Exception("Narrowed an atomic view");
        byte[] data = [0x7b, 0, 0, 0, 0, 0x38];
        Unsafe.WriteUnaligned(ref data[1], 0x1020304);
        if (Unsafe.ReadUnaligned<int>(ref data[1]) != 0x1020304 || data[0] != 0x7b || data[5] != 0x38)
            throw new Exception("Incorrect interior pointer width");
        Bytes bytes = default;
        Unsafe.WriteUnaligned(ref bytes.A, 0x01020304);
        if (bytes.D != (BitConverter.IsLittleEndian ? 1 : 4) || Narrow(-1) != 0x1234)
            throw new Exception("Wrong byte order or promoted slot");
        long larger = 0;
        Unsafe.WriteUnaligned(ref Unsafe.AddByteOffset(ref Unsafe.As<long, byte>(ref larger), 1), value);
        if (Unsafe.ReadUnaligned<int>(ref Unsafe.AddByteOffset(ref Unsafe.As<long, byte>(ref larger), 1)) != value)
            throw new Exception("Wrong offset");
        Span<int> words = new int[] { -1 };
        if (First(Unsafe.As<Span<int>, Span<uint>>(ref words)) != uint.MaxValue)
            throw new Exception("Lost span representation");
        Copy(0x5060708, sizeof(int));
    }
}
