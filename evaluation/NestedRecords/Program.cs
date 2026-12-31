using System.Runtime.InteropServices;

internal static class Program
{
    [StructLayout(LayoutKind.Explicit)]
    private struct Value
    {
        // Deliberately declared out of physical order.
        [FieldOffset(16), MarshalAs(UnmanagedType.LPUTF8Str)] public string? Label;
        [FieldOffset(8)] public bool Enabled;
        [FieldOffset(0)] public int Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        public short Kind;
        public Value Data;
        public string? Title;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Auto { public string? Text; }

    [DllImport("FieldInterop")] private static extern int Inspect(Entry value);
    [DllImport("FieldInterop")] private static extern int Change(ref Entry value);
    [DllImport("FieldInterop")] private static extern void Fill(out Entry value);
    [DllImport("FieldInterop")] private static extern int Many([In, Out] Entry[]? values, int length);
    [DllImport("FieldInterop", EntryPoint = "Inspect")] private static extern int Invalid(Auto value);

    private static Entry Make(int id) => new()
    {
        Kind = 12, Data = new Value { Enabled = true, Label = "a雪", Id = id }, Title = "Δa"
    };

    private static int Main()
    {
        var item = Make(7);
        Check(Marshal.OffsetOf<Value>(nameof(Value.Enabled)) == 8 && Marshal.OffsetOf<Value>(nameof(Value.Label)) == 16);
        Check(Marshal.SizeOf<Entry>() == (IntPtr.Size == 8 ? 40 : 28));
        Check(Inspect(item) == 1 && item.Data.Label == "a雪");
        Check(Change(ref item) == 1 && !item.Data.Enabled && item.Data.Id == 17
            && item.Data.Label == "new" && item.Title == "Δb");
        Check(Many(null, -1) == 1 && Many(Array.Empty<Entry>(), 0) == 1);
        var entries = new[] { Make(3), Make(4) };
        Check(Many(entries, 2) == 1 && entries[0].Data.Label == "b雪" && entries[1].Data.Label == "new"
            && entries[1].Data.Id == 14 && entries[1].Title == "Δb" && !entries[1].Data.Enabled);
        try { Invalid(new Auto { Text = "invalid" }); return 1; }
        catch (MarshalDirectiveException) { Check(true); }
        Fill(out var added);
        Check(added.Kind == 11 && added.Data.Enabled && added.Data.Id == 90 && added.Data.Label == "new");
        Console.WriteLine(added.Title is null ? "null title" : "title length " + added.Title.Length);
        Check(added.Title is null);
        return 100;
    }

    private static void Check(bool pass)
    {
        if (!pass) throw new Exception("Native record mismatch");
        Console.WriteLine("PASS");
    }
}
