using System.Text;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

static class Buffers
{
    static Span<int> HeapSlice()
    {
        var a = new int[] { 0, 3, 9, 6, 4, 7, 1, 42 };
        return a.AsSpan(2, 4);
    }

    // Every caller keeps only an interior pointer. Exercise more than one
    // collector batch, including repeated addresses and stack memory.
    static int Nested(int depth)
    {
        var slice = HeapSlice();
        slice[2] = depth;
        Span<int> scratch = stackalloc int[1];
        scratch[0] = depth;
        if (depth == 0) GC.Collect();
        int rest = depth == 0 ? 0 : Nested(depth - 1);
        return rest + slice[2] + scratch[0];
    }

    private sealed class Residue : IEqualityComparer<int>
    {
        public bool Equals(int x, int y) => x % 10 == y % 10;
        public int GetHashCode(int value) => value % 10;
    }

    static void Search()
    {
        ReadOnlySpan<int> numbers = [2, 3, 5, 7, 3, 2, 9];
        ReadOnlySpan<int> part = [3, 2];
        var eq = new Residue();
        Console.WriteLine(numbers.IndexOf(part));
        Console.WriteLine(numbers.LastIndexOf([3]));
        Console.WriteLine(numbers.StartsWith(3));
        Console.WriteLine(numbers.EndsWith(3));
        Console.WriteLine(numbers.StartsWith(2));
        Console.WriteLine(numbers.EndsWith(9));
        Console.WriteLine(numbers.Contains(19, eq));
        Console.WriteLine(numbers.IndexOfAny(part));
        Console.WriteLine(numbers.LastIndexOfAny(part));
        Console.WriteLine(numbers.IndexOfAnyExcept(part));
        Console.WriteLine(numbers.LastIndexOfAnyExcept(part));
        Console.WriteLine(numbers.IndexOfAnyExcept(2));
        Console.WriteLine(numbers.LastIndexOfAnyExcept(9));
        Console.WriteLine(numbers.IndexOfAnyInRange(4, 7));
        Console.WriteLine(numbers.SequenceEqual([12, 13, 15, 17, 13, 12, 19], eq));
        Console.WriteLine(numbers.Slice(1, 3).SequenceEqual([3, 5, 7]));
        Console.WriteLine(numbers.StartsWith(ReadOnlySpan<int>.Empty));
        Console.WriteLine(ReadOnlySpan<int>.Empty.EndsWith(9));
        Span<int> padded = stackalloc int[] { 0, 0, 1, 2, 0 };
        Console.WriteLine(padded.TrimStart(0).Length);
    }

    static void Overlap()
    {
        Span<byte> raw = stackalloc byte[27];
        raw.Fill(0xfe);
        Span<uint> words = MemoryMarshal.Cast<byte, uint>(raw.Slice(1, 24));
        for (uint i = 0; i < words.Length; ++i) words[(int)i] = 0x11121314 + i;
        BinaryPrimitives.ReverseEndianness(words.Slice(0, 5), words.Slice(1));
        for (int i = 0; i < words.Length; ++i) Console.WriteLine(words[i]);
        BinaryPrimitives.ReverseEndianness(words.Slice(1), words);
        for (int i = 0; i < words.Length; ++i) Console.WriteLine(words[i]);
        BinaryPrimitives.ReverseEndianness(words, words);
        words.Reverse();
        for (int i = 0; i < words.Length; ++i) Console.WriteLine(words[i]);
        Console.WriteLine((int)raw[0]);
        Console.WriteLine((int)raw[25]);
        try { BinaryPrimitives.ReverseEndianness(words, words.Slice(1)); }
        catch (ArgumentException) { Console.WriteLine("short reverse buffer"); }
        BinaryPrimitives.ReverseEndianness(ReadOnlySpan<uint>.Empty, Span<uint>.Empty);
    }

    static void Units(string value)
    {
        Console.WriteLine(value.Length);
        for (int i = 0; i < value.Length; ++i) Console.WriteLine((int)value[i]);
    }

    static void Codec(Encoding codec)
    {
        const string sample = "\0A\u007f\u0080\u07ff\u0800水😀\ud834B\udc00";
        Console.WriteLine(codec.CodePage);
        Console.WriteLine(codec.IsSingleByte);
        foreach (byte b in codec.GetPreamble()) Console.WriteLine((int)b);
        Console.WriteLine(codec.GetByteCount(sample));
        byte[] raw = codec.GetBytes(sample);
        foreach (byte b in raw) Console.WriteLine((int)b);
        Units(codec.GetString(raw));
        Span<byte> padded = stackalloc byte[80];
        int length = codec.GetBytes(sample.AsSpan(), padded.Slice(1));
        Console.WriteLine(padded.Slice(1, length).SequenceEqual(raw));
        Console.WriteLine(codec.GetCharCount(padded.Slice(1, length)));
        Span<char> chars = stackalloc char[24];
        int count = codec.GetChars(padded.Slice(1, length), chars);
        Units(new string(chars.Slice(0, count)));
        try { codec.GetBytes(sample.AsSpan(), padded.Slice(0, 1)); }
        catch (ArgumentException) { Console.WriteLine("short destination"); }
        byte[] bad = [0x61, 0xc0, 0x81, 0xe0, 0x80, 0x80, 0xf4, 0x90, 0x80, 0x80, 0xed, 0xa0, 0x80, 0x41, 0xf0, 0x90, 0x80];
        Units(codec.GetString(bad, 1, bad.Length - 1));
        Units(codec.GetString(bad.AsSpan().Slice(0, bad.Length - 2)));
    }

    static void Main()
    {
        Span<int> writable = stackalloc int[] { 1, 2, 3 };
        var cursor = writable.GetEnumerator();
        while (cursor.MoveNext()) cursor.Current *= 2;
        ReadOnlySpan<int> readable = writable;
        var view = readable.GetEnumerator();
        while (view.MoveNext()) Console.WriteLine(view.Current);
        var empty = readable.Slice(0, 0).GetEnumerator();
        Console.WriteLine(empty.MoveNext());
        foreach (var value in new[] { "alpha", "beta", "gamma" }.AsSpan()[1..])
            Console.WriteLine(value);
        Search();
        Overlap();
        Codec(Encoding.ASCII);
        Codec(Encoding.UTF8);
        Codec(Encoding.Default);
        Codec(Encoding.Unicode);
        Codec(Encoding.BigEndianUnicode);
        Console.WriteLine(Nested(270));
        int[] values = Array.Empty<int>();
        Console.WriteLine(ReferenceEquals(values, Array.Empty<int>()));
        Array.Resize(ref values, 9);
        Array.Fill(values, 2);
        Array.Fill(values, -7, 1, 3);
        Array.Copy(values, 1, values, 2, 6);
        Console.WriteLine(values[4]);
        Array.Clear(values, 2, 2);
        Console.WriteLine(values[3]);
        Array.Resize(ref values, 5);
        Console.WriteLine(values[4]);
        object[] items = new string[1];
        try { Span<object> illegal = items; Console.WriteLine(illegal.Length); }
        catch (ArrayTypeMismatchException) { Console.WriteLine("span covariance"); }
        try { ref object bad = ref items[0]; bad = new object(); }
        catch (ArrayTypeMismatchException) { Console.WriteLine("array covariance"); }
        Span<byte> buffer = stackalloc byte[27];
        buffer.Fill(0xff);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.Slice(1), 0x12345678);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.Slice(5), -12345678912345L);
        BinaryPrimitives.WriteSingleBigEndian(buffer.Slice(13), 2.5f);
        Console.WriteLine(buffer[0]);
        Console.WriteLine(buffer[1]);
        Console.WriteLine(BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(1)));
        Console.WriteLine(BinaryPrimitives.ReadInt64LittleEndian(buffer.Slice(5)));
        Console.WriteLine(BinaryPrimitives.ReadSingleBigEndian(buffer.Slice(13)));
        Console.WriteLine(BinaryPrimitives.ReverseEndianness((short)-125));
        var native = BitConverter.GetBytes(0x11223344);
        Console.WriteLine(native[0] == (BitConverter.IsLittleEndian ? 0x44 : 0x11));
        Console.WriteLine(BitConverter.ToInt32(native, 0));
        Console.WriteLine(BitConverter.SingleToUInt32Bits(-1.25f));
        var slice = HeapSlice();
        GC.Collect();
        ref var first = ref MemoryMarshal.GetReference(slice);
        Unsafe.Add(ref first, 2) = -888;
        slice.Slice(0, 3).CopyTo(slice.Slice(1));
        var copy = slice.ToArray();
        slice.Clear();
        Console.WriteLine(copy[3]);
        Console.WriteLine(first);
        Console.WriteLine(slice.Length);
        ReadOnlySpan<int> table = [0x10203040, -1, 70000, 17];
        Console.WriteLine(table[0]);
        Console.WriteLine(table[1]);
        ReadOnlySpan<byte> bytes = "big endian 你好"u8;
        Console.WriteLine(bytes.Length);
        Console.WriteLine(bytes[11]);
        try { Console.WriteLine(BinaryPrimitives.ReadInt32BigEndian(buffer.Slice(25))); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("short input"); }
    }
}
