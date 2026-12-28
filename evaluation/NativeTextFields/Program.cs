using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct Entry
{
    [MarshalAs(UnmanagedType.LPWStr)] public string? Caption;
    [MarshalAs(UnmanagedType.LPWStr)] public string? Value;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Packed
{
    public byte Tag;
    [MarshalAs(UnmanagedType.LPWStr)] public string? Text;
    public bool Visible;
    [MarshalAs(UnmanagedType.LPStr)] public string? Label;
    public int Code;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct Mixed
{
    public string? Text;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 4)] public string? Prefix;
    [MarshalAs(UnmanagedType.LPUTF8Str)] public string? Encoded;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Rect
{
    public int Left, Top, Right, Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRects
{
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public Rect[]? Bounds;
    public nint Tag;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Position
{
    public nint First, Second;
    public int X, Y, Width, Height;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct InlineRects
{
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public Rect[]? Bounds;
    public Position Position;
}

internal static class Program
{
    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[] MakeCopy(int n)
    {
        int size = Marshal.SizeOf<Entry>();
        var bytes = new byte[size * 2];
        for (int i = 0; i < 2; ++i)
        {
            var entry = new Entry
            {
                Caption = new string('中', n + i) + " file",
                Value = i == 0 ? string.Join(";", new[] { "*.dat", "*.bin" }) : null
            };
            nint temp = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(entry, temp, false);
                Marshal.Copy(temp, bytes, i * size, size);
            }
            finally { Marshal.FreeHGlobal(temp); }
        }
        return bytes;
    }

    private static void CopyEntries()
    {
        int size = Marshal.SizeOf<Entry>();
        Check(size == 2 * IntPtr.Size, "size");
        byte[] bytes = MakeCopy(2);
        GC.Collect();
        nint start = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, start, bytes.Length);
            for (int i = 0; i < 2; ++i)
            {
                nint p = start + i * size;
                nint caption = Marshal.ReadIntPtr(p);
                nint value = Marshal.ReadIntPtr(p, IntPtr.Size);
                Check(caption != 0 && Marshal.ReadInt16(caption) == '中', "UTF-16 first");
                Check(i == 0 ? value != 0 && Marshal.ReadInt16(value) == '*' : value == 0, "UTF-16 second");
                var first = Marshal.PtrToStructure<Entry>(p);
                var second = Marshal.PtrToStructure<Entry>(p);
                Check(first.Caption == new string('中', 2 + i) + " file" && second.Caption == first.Caption, "roundtrip");
                // The physical pointer must be null (checked above). NativeAOT
                // reads it as an empty string, CoreCLR reads it as null.
                Check(i == 0 ? first.Value == "*.dat;*.bin" : string.IsNullOrEmpty(first.Value), "null field");
                Check(second.Value == first.Value, "second read");
                Check(Marshal.PtrToStringUni(caption) == first.Caption, "native storage");
                Marshal.DestroyStructure<Entry>(p);
                GC.Collect();
                Check(second.Caption == new string('中', 2 + i) + " file", "managed copy");
            }
        }
        finally { Marshal.FreeHGlobal(start); }
        Console.WriteLine("copied fields");
    }

    private static void Replace()
    {
        nint p = Marshal.AllocHGlobal(Marshal.SizeOf<Packed>());
        try
        {
            Check(Marshal.OffsetOf<Packed>(nameof(Packed.Text)) == 1, "packed offset");
            var item = new Packed { Tag = 29, Text = "old", Visible = false, Label = "test", Code = 0x12345678 };
            Marshal.StructureToPtr(item, p, false);
            item.Text = "中\0suffix";
            item.Visible = true;
            item.Label = "";
            Marshal.StructureToPtr(item, p, true);
            Check(Marshal.ReadByte(p) == 29 && Marshal.ReadInt32(p, 1 + IntPtr.Size) == 1, "native bool");
            var copy = Marshal.PtrToStructure<Packed>(p);
            Check(copy.Text == "中" && copy.Visible && copy.Label == "" && copy.Code == item.Code, "packed copy");
            Marshal.DestroyStructure<Packed>(p);
        }
        finally { Marshal.FreeHGlobal(p); }
        Console.WriteLine("replacement");
    }

    private static void Inline()
    {
        nint p = Marshal.AllocHGlobal(Marshal.SizeOf<Mixed>());
        try
        {
            var item = new Mixed { Text = "∆", Prefix = "abcde", Encoded = "λ中" };
            Marshal.StructureToPtr(item, p, false);
            Check(Marshal.PtrToStringUni(Marshal.ReadIntPtr(p)) == item.Text, "default unicode");
            var copy = Marshal.PtrToStructure<Mixed>(p);
            Check(copy.Text == item.Text && copy.Prefix == "abc" && copy.Encoded == item.Encoded, "mixed");
            Marshal.DestroyStructure<Mixed>(p);
        }
        finally { Marshal.FreeHGlobal(p); }
        Console.WriteLine("inline and pointer strings");
    }

    private static void Arrays()
    {
        Check(Marshal.SizeOf<Rect>() == 16, "rectangle stride");
        Check(Marshal.SizeOf<NativeRects>() == 48 + IntPtr.Size && Marshal.OffsetOf<NativeRects>(nameof(NativeRects.Tag)) == 48, "array extent");
        Check(Marshal.SizeOf<InlineRects>() == 48 + Marshal.SizeOf<Position>(), "nested extent");
        nint p = Marshal.AllocHGlobal(Marshal.SizeOf<InlineRects>());
        try
        {
            var native = new NativeRects { Tag = 0x1234, Bounds =
            [
                new Rect { Left = -2, Top = 3 },
                new Rect { Right = 456 },
                new Rect { Bottom = -789 }
            ] };
            Marshal.StructureToPtr(native, p, false);
            Check(Marshal.ReadInt32(p) == -2 && Marshal.ReadInt32(p, 24) == 456 &&
                Marshal.ReadInt32(p, 44) == -789 && Marshal.ReadIntPtr(p, 48) == 0x1234, "native bytes");
            Marshal.WriteInt32(p, 16, 25);
            var copy = Marshal.PtrToStructure<NativeRects>(p);
            Check(copy.Bounds?.Length == 3 && copy.Bounds[1].Left == 25 && copy.Tag == native.Tag, "array read");
            Check(!ReferenceEquals(copy.Bounds, native.Bounds) && copy.Bounds!.GetType() == typeof(Rect[]), "array identity");
            copy.Bounds![0].Left = 47;
            Marshal.StructureToPtr(copy, p, true);
            Check(Marshal.ReadInt32(p) == 47 && native.Bounds![0].Left == -2, "array write");
            Marshal.DestroyStructure<NativeRects>(p);

            var nested = new InlineRects { Bounds = native.Bounds, Position = new Position { Second = 0x4567, Flags = 0xAF } };
            Marshal.StructureToPtr(nested, p, false);
            Check(Marshal.ReadIntPtr(p, 48 + IntPtr.Size) == 0x4567, "embedded pointers");
            var read = Marshal.PtrToStructure<InlineRects>(p);
            Check(read.Position.Flags == 0xAF && read.Bounds![2].Bottom == -789, "nested read");
            Marshal.DestroyStructure<InlineRects>(p);

            native.Bounds = null;
            Marshal.StructureToPtr(native, p, false);
            // Record both runtime decisions. CoreCLR clears this range
            // and rejects a short input. NativeAOT 11 on Windows differs.
            bool cleared = true;
            for (int offset = 0; offset < 48; offset += 4)
                cleared &= Marshal.ReadInt32(p, offset) == 0;
            Console.WriteLine(cleared ? "null array cleared" : "null array retained");
            Marshal.DestroyStructure<NativeRects>(p);

            native.Bounds = new Rect[2];
            try { Marshal.StructureToPtr(native, p, false); }
            catch (ArgumentException)
            {
                Console.WriteLine("short array rejected");
                return;
            }
            Console.WriteLine("short array accepted");
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    private static void RawCopies()
    {
        // Keep guard bytes on both sides of each unaligned target. The
        // standalone BOOL and ANSI char have different sizes in managed IL.
        nint block = Marshal.AllocHGlobal(64);
        try
        {
            nint p = block + 1;
            byte[] data = new byte[64];
            Array.Fill(data, (byte)0xa5);
            Marshal.Copy(data, 0, block, data.Length);
            Marshal.StructureToPtr(true, p, false);
            Marshal.Copy(block, data, 0, data.Length);
            Check(data[0] == 0xa5 && data[5] == 0xa5 && BitConverter.ToInt32(data, 1) == 1, "BOOL size");
            data[1] = 0;
            data[2] = 2;
            Marshal.Copy(data, 0, block, data.Length);
            Check(Marshal.PtrToStructure<bool>(p), "nonzero BOOL");
            Marshal.StructureToPtr('Z', p, false);
            Marshal.Copy(block, data, 0, data.Length);
            Check(data[0] == 0xa5 && data[1] == 'Z' && data[2] == 2 && Marshal.PtrToStructure<char>(p) == 'Z',
                "ANSI char size");
            Marshal.StructureToPtr(new Rect { Left = 23, Top = -17, Right = 191, Bottom = 53 }, p, true);
            Rect value = Marshal.PtrToStructure<Rect>(p);
            Check(value.Left == 23 && value.Top == -17 && value.Right == 191 && value.Bottom == 53,
                "unaligned copy");
            Marshal.DestroyStructure<Rect>(p);
            Marshal.Copy(block, data, 0, data.Length);
            Check(data[0] == 0xa5 && data[17] == 0xa5, "overrun");
        }
        finally { Marshal.FreeHGlobal(block); }

        try { _ = Marshal.PtrToStructure<Rect>(0); }
        catch (NullReferenceException) { Console.WriteLine("raw read null"); }
        try { Marshal.StructureToPtr(new Rect(), 0, false); }
        catch (ArgumentNullException e) { Console.WriteLine("raw write " + e.ParamName); }
        try { Marshal.DestroyStructure<Rect>(0); }
        catch (ArgumentNullException e) { Console.WriteLine("raw destroy " + e.ParamName); }
    }

    public static void Main()
    {
        RawCopies();
        CopyEntries();
        Replace();
        Inline();
        Arrays();
        try { Marshal.StructureToPtr(new Entry(), 0, false); }
        catch (ArgumentNullException e) { Console.WriteLine("write " + e.ParamName); }
        try { Marshal.DestroyStructure<Entry>(0); }
        catch (ArgumentNullException e) { Console.WriteLine("destroy " + e.ParamName); }
        try { _ = Marshal.PtrToStructure<Entry>(0); }
        catch (NullReferenceException) { Console.WriteLine("read null"); }
    }
}
