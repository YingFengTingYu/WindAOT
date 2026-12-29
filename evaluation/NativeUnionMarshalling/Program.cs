using System.Runtime.InteropServices;

internal static class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Small
    {
        public int Kind;
        public nint Serial;
        public bool Sent;
        public nint Destination;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Large
    {
        public int Kind;
        public nint Serial;
        public bool Sent;
        public nint Destination, Detail;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Padding
    {
        public nint P0, P1, P2, P3, P4, P5, P6, P7, P8, P9, P10, P11;
        public nint P12, P13, P14, P15, P16, P17, P18, P19, P20, P21, P22, P23;
    }

    // Each arm overlaps the previous one. The final raw arm covers all 24 pointer-sized words.
    [StructLayout(LayoutKind.Explicit)]
    private struct Message
    {
        [FieldOffset(0)] public int Kind;
        [FieldOffset(0)] public Small Short;
        [FieldOffset(0)] public Large Long;
        [FieldOffset(0)] public Padding Raw;
    }

    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Auto)]
    private struct Key
    {
        [FieldOffset(0), MarshalAs(UnmanagedType.Bool)] public bool Pressed;
        [FieldOffset(4), MarshalAs(UnmanagedType.U2)] public ushort Count;
        [FieldOffset(6), MarshalAs(UnmanagedType.U2)] public ushort Code;
        [FieldOffset(8), MarshalAs(UnmanagedType.U2)] public ushort Scan;
        [FieldOffset(10)] public char Symbol;
        [FieldOffset(12), MarshalAs(UnmanagedType.U4)] public uint State;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Words { public uint A, B, C, D; }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Payload
    {
        [FieldOffset(0)] public Key Data;
        [FieldOffset(0)] public Words Raw;
        [FieldOffset(0)] public uint Last;
    }

    // The optional diagnostic reverses the order. CoreCLR and NativeAOT can then differ.
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Reversed
    {
        [FieldOffset(0)] public Words Raw;
        [FieldOffset(0)] public Key Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Record { public ushort Kind, Reserved; public Payload Payload; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Narrow { public char Value; public byte Marker; }

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Auto)]
    private struct Auto { public char Value; public byte Marker; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Packed { public byte Prefix; public bool Enabled; public ushort Tag; }

    [StructLayout(LayoutKind.Sequential, Size = 5)]
    private struct Cell { public bool Flag; public byte Code; }

    [StructLayout(LayoutKind.Explicit, Size = 5)]
    private struct Overlay
    {
        [FieldOffset(0)] public bool Flag;
        [FieldOffset(4)] public byte Code;
    }

    [DllImport("native_union", CallingConvention = CallingConvention.Cdecl)]
    private static extern void update_message(nint token, ref Message value);

    [DllImport("native_union", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Auto, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool fill_records(nint token,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] Record[] records, uint count, out uint written);

    [DllImport("native_union", CallingConvention = CallingConvention.Cdecl)]
    private static extern uint update_reversed(ref Reversed value);

    [DllImport("native_union", CallingConvention = CallingConvention.Cdecl, EntryPoint = "read_width")]
    private static extern int Width(ref Narrow value);

    [DllImport("native_union", CallingConvention = CallingConvention.Cdecl, EntryPoint = "read_width")]
    private static extern int Width(ref Auto value);

    [DllImport("native_union", CallingConvention = CallingConvention.Cdecl, EntryPoint = "edit", ExactSpelling = true)]
    private static extern int ReadOnly([In] Packed[]? values);

    [DllImport("native_union", CallingConvention = CallingConvention.Cdecl, EntryPoint = "edit", ExactSpelling = true, SetLastError = true)]
    private static extern int Edit([In, Out, MarshalAs(UnmanagedType.LPArray)] Packed[] values);

    [DllImport("native_union", CallingConvention = CallingConvention.Cdecl, EntryPoint = "cells")]
    private static extern int CheckCells([In, Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.I4)] Cell[] values);

    [DllImport("native_union", CallingConvention = CallingConvention.Cdecl, EntryPoint = "cells")]
    private static extern int CheckCells([In, Out] Overlay[] values);

    [DllImport("native_union", CallingConvention = CallingConvention.Cdecl, EntryPoint = "assign")]
    private static extern void Assign([In, Out] Cell[] first, [In, Out] Cell[] second);

    [DllImport("native_union", CallingConvention = CallingConvention.Cdecl, EntryPoint = "assign")]
    private static extern void Assign(ref Cell first, ref Cell second);

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
    }

    private static void Main(string[] args)
    {
        Message m = default;
        m.Short.Serial = 52;
        m.Raw.P2 = 0x0200;
        m.Raw.P23 = 71;
        update_message(77, ref m);
        Check(m.Kind == 1 && m.Long.Serial == 39 && m.Short.Destination == 41 &&
              m.Long.Detail == 43 && m.Raw.P23 == 987, "nested structure and trailing padding");
        Check(!m.Short.Sent && !m.Long.Sent && m.Raw.P2 == 0x0300, "raw word after bool");
        Console.WriteLine("union by reference passed");

        // Only two native records are written. Out-only marshalling copies the zeroed tail too.
        Record[] batch = new Record[3];
        batch[0].Kind = 77;
        batch[2].Kind = 99;
        batch[2].Payload.Raw.D = 123;
        Check(fill_records(9, batch, 2, out uint written) && written == 2, "output count");
        Check(batch[0].Kind == 11 && batch[0].Reserved == 12 &&
              !batch[0].Payload.Data.Pressed && batch[0].Payload.Last == 0x0200 &&
              batch[0].Payload.Data.Count == 13 && batch[0].Payload.Data.Code == 14 &&
              batch[0].Payload.Data.Scan == 15 && batch[0].Payload.Data.Symbol == '\u4e2d' &&
              batch[0].Payload.Raw.D == 0x12345678, "first record and overlapping char");
        Check(batch[1].Kind == 21 && batch[1].Reserved == 22 && batch[1].Payload.Data.Pressed &&
              batch[1].Payload.Last == 0x01000001 && batch[1].Payload.Data.Symbol == '\u6162' &&
              batch[1].Payload.Data.State == 0x44221155, "second record and stride");
        Check(batch[2].Kind == 0 && batch[2].Payload.Raw.D == 0, "output tail");
        Console.WriteLine("union array passed");

        Narrow n = new() { Value = 'A', Marker = 126 };
        int width = Width(ref n);
        Check(width == 1 && n.Value == 'Y' && n.Marker == 'K', "default char width");
        Console.WriteLine("default char passed");

        Packed[] packed = [new() { Prefix = 7, Enabled = true, Tag = 18 },
                           new() { Prefix = 8, Enabled = false, Tag = 19 }];
        Check(ReadOnly(null) == 0 && ReadOnly(packed) == 1, "null pointer or packed input");
        Check(packed[0].Enabled && !packed[1].Enabled && packed[1].Tag == 19, "input-only isolation");
        int edited = Edit(packed);
        int error = Marshal.GetLastPInvokeError();
        Check(edited == 1 && error == 73, "input/output return and last error");
        Check(!packed[0].Enabled && packed[1].Enabled && packed[1].Tag == 999, "unaligned bool or native stride");
        Console.WriteLine("packed array passed");

        Cell[] cells = [new() { Flag = true, Code = 17 }, new() { Code = 35 }];
        Overlay[] overlay = [new() { Flag = true, Code = 17 }, new() { Code = 35 }];
        Check(Marshal.SizeOf<Cell>() == 5 && Marshal.SizeOf<Overlay>() == 5, "explicit native size");
        Check(CheckCells(cells) == 1 && cells[1].Flag && cells[1].Code == 42, "sequential stride");
        Check(CheckCells(overlay) == 1 && overlay[1].Flag && overlay[1].Code == 42, "explicit stride");
        Assign(cells, cells);
        Check(cells[0].Code == 22, "array alias");
        Assign(ref cells[1], ref cells[1]);
        Check(cells[1].Code == 22, "byref alias");
        Assign(ref cells[0], ref cells[1]);
        Check(cells[0].Code == 11 && cells[1].Code == 22, "distinct byrefs");
        Console.WriteLine("explicit size and writeback order passed");

        if (args.Length == 1 && args[0] == "--layout-details")
        {
            Reversed r = default;
            r.Raw.A = 0x0200;
            r.Data.Symbol = 'F';
            uint sent = update_reversed(ref r);
            Console.WriteLine($"reversed sent={sent:x} pressed={r.Data.Pressed} raw={r.Raw.A:x} char={(int)r.Data.Symbol:x}");
            Auto a = new() { Value = 'A', Marker = 126 };
            int autoWidth = Width(ref a);
            Console.WriteLine($"auto width={autoWidth} char={(int)a.Value:x} marker={a.Marker}");
        }
    }
}
