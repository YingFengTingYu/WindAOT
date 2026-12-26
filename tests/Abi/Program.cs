using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
struct Packet
{
    public byte Tag;
    public nint Index;
    public ulong Stamp;
    public short Bias;
}

static class Program
{
    static Span<byte> Payload()
    {
        var packets = new Packet[2];
        packets[1] = new Packet { Tag = 17, Index = -2, Stamp = 0x0123456789abcdef, Bias = -100 };
        return MemoryMarshal.AsBytes(packets.AsSpan(1));
    }

    static void NativeIntegers(long value)
    {
        nint narrow = unchecked((nint)value);
        Console.WriteLine((long)narrow == (IntPtr.Size == 4 ? (int)value : value));
        bool overflow = false;
        try { _ = checked((nint)value); }
        catch (OverflowException) { overflow = true; }
        Console.WriteLine(overflow == (IntPtr.Size == 4));
        nuint all = unchecked((nuint)(-1));
        Console.WriteLine((ulong)all == (UIntPtr.Size == 4 ? uint.MaxValue : ulong.MaxValue));
        Console.WriteLine((all >> (IntPtr.Size * 8 - 1)) == 1);
    }

    static void Layout()
    {
        var bytes = Payload();
        GC.Collect();
        Console.WriteLine(bytes.Length == 11 + IntPtr.Size && bytes.Length == Unsafe.SizeOf<Packet>());
        Console.WriteLine(bytes[0]);
        Console.WriteLine(bytes[1] == (BitConverter.IsLittleEndian ? 0xfe : 0xff));
        Console.WriteLine(bytes[1 + IntPtr.Size] == (BitConverter.IsLittleEndian ? 0xef : 1));
        var p = MemoryMarshal.Read<Packet>(bytes);
        Console.WriteLine((long)p.Index);
        Console.WriteLine(p.Stamp);
        Console.WriteLine(p.Bias);
        p.Index = 123;
        Span<byte> dest = stackalloc byte[29];
        dest.Fill(0x55);
        var sub = dest.Slice(1);
        MemoryMarshal.Write(sub, in p);
        var typed = MemoryMarshal.Cast<byte, Packet>(sub);
        Console.WriteLine(typed.Length == sub.Length / bytes.Length);
        Console.WriteLine((long)typed[0].Index);
        typed[0].Bias = 91;
        var back = Unsafe.ReadUnaligned<Packet>(ref sub[0]);
        Console.WriteLine(back.Bias);
        Unsafe.WriteUnaligned(ref bytes[0], back);
        Console.WriteLine(MemoryMarshal.TryRead<Packet>(bytes, out var read) && read.Bias == 91);
        Console.WriteLine(MemoryMarshal.TryWrite(bytes, in p) && MemoryMarshal.Read<Packet>(bytes).Bias == -100);
        Console.WriteLine(!MemoryMarshal.TryRead<Packet>(dest.Slice(27), out read) && read.Tag == 0 && read.Stamp == 0);
        Console.WriteLine(!MemoryMarshal.TryWrite(dest.Slice(27), in p) && dest[27] == 0x55);
        try { MemoryMarshal.Read<Packet>(dest.Slice(27)); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("short packet"); }
    }

    static void Endian()
    {
        Span<byte> buffer = stackalloc byte[11];
        buffer.Fill(0xcc);
        Console.WriteLine(BinaryPrimitives.TryWriteInt64BigEndian(buffer.Slice(1), -123456789012345));
        Console.WriteLine(BinaryPrimitives.TryReadInt64BigEndian(buffer.Slice(1), out var wide) && wide == -123456789012345);
        Console.WriteLine(buffer[1] == 0xff && buffer[8] == 0x87);
        Console.WriteLine(BinaryPrimitives.TryWriteSingleLittleEndian(buffer.Slice(3), -1.25f));
        Console.WriteLine(BinaryPrimitives.TryReadSingleLittleEndian(buffer.Slice(3), out var f) && f == -1.25f);
        Console.WriteLine(!BinaryPrimitives.TryReadInt64BigEndian(buffer.Slice(7), out wide) && wide == 0);
        Console.WriteLine(!BinaryPrimitives.TryWriteInt32LittleEndian(buffer.Slice(9), 1) && buffer[9] == 0xcc);
        Console.WriteLine(BitConverter.TryWriteBytes(buffer.Slice(1), 0xfedcba98u));
        Console.WriteLine(buffer[1] == (BitConverter.IsLittleEndian ? 0x98 : 0xfe));
        Console.WriteLine(!BitConverter.TryWriteBytes(buffer.Slice(10), (short)123) && buffer[10] == 0xcc);
    }

    static void Main()
    {
        NativeIntegers(0x12345678abcdef01);
        Layout();
        Endian();
    }
}
