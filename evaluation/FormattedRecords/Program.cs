using System.Runtime.InteropServices;

internal static class Program
{
    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)]
    private sealed class Item
    {
        [FieldOffset(0)] public int Id;
        [FieldOffset(4)] public bool Selected;
        [FieldOffset(8)] public string? Name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Row
    {
        public int Id;
        public bool Selected;
        public string? Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Group
    {
        public int Number;
        public Item? First;
    }

    [DllImport("LayoutInterop")]
    private static extern int Update([In, Out, MarshalAs((UnmanagedType)40)] object? item);

    [DllImport("LayoutInterop")]
    private static extern int Edit(ref Group group);

    [DllImport("LayoutInterop")]
    private static extern int Seed(out Group group);

    [DllImport("LayoutInterop")]
    [return: MarshalAs(UnmanagedType.Struct)]
    private static extern decimal ReverseSign(decimal value);

    private static int Main()
    {
        int size = Marshal.SizeOf<Item>();
        Check(size == 8 + IntPtr.Size && Marshal.SizeOf<Row>() == size);
        var item = new Item { Id = 21, Name = "alpha" };
        Check(Update(null) == -1);
        Check(Update(item) == 1 && item.Selected && item.Id == 22 && item.Name == "Alpha");
        object box = new Row { Id = 21, Name = "alpha" };
        Check(Update(box) == 1 && (Row)box is { Selected: true, Id: 22, Name: "Alpha" });
        var group = new Group { Number = 9, First = item };
        Check(Edit(ref group) == 1 && group.First is { Id: 23, Selected: false, Name: "Alpha" });
        Check(group.First != item && item.Id == 22 && item.Selected);
        Check(Seed(out var seeded) == 1 && seeded.Number == 4
            && seeded.First is { Id: 81, Selected: true, Name: "hello" });

        IntPtr memory = Marshal.AllocHGlobal(size + 1);
        try
        {
            IntPtr address = memory + 1;
            Marshal.StructureToPtr(group.First!, address, false);
            try
            {
                var other = new Item();
                Marshal.PtrToStructure(address, other);
                Check(other.Id == 23 && !other.Selected && other.Name == "Alpha");
                Marshal.StructureToPtr(seeded.First!, address, true);
                Marshal.PtrToStructure(address, other);
                Check(other.Id == 81 && other.Selected && other.Name == "hello");
            }
            finally { Marshal.DestroyStructure<Item>(address); }
        }
        finally { Marshal.FreeHGlobal(memory); }

        decimal amount = new decimal(1234, 7, 8, false, 4);
        Check(ReverseSign(amount) == -amount);
        return 100;
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Exception("Formatted record mismatch");
        Console.WriteLine("PASS");
    }
}
