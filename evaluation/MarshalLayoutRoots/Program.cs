using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 2)]
sealed class Packet
{
    public static int Created;
    public byte Tag;
    public bool Enabled;
    public char Letter;
    [MarshalAs(UnmanagedType.LPWStr)] public string Name;

    private Packet() => Created++;
    public static Packet Create() => new Packet { Tag = 5, Enabled = true, Letter = '风', Name = "winter" };
}

[StructLayout(LayoutKind.Sequential)]
struct Sized
{
    public byte A;
    public long B;
}

[StructLayout(LayoutKind.Sequential)]
sealed class TokenOnly
{
    public int Number;
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static nint Lookup(Type type, string name) => Marshal.OffsetOf(type, name);

    static void Check(bool valid, string reason)
    {
        if (!valid) throw new InvalidOperationException(reason);
    }

    static void MainChecks()
    {
        int size = Marshal.SizeOf(typeof(Packet));
        Check(size == 8 + IntPtr.Size, "size");
        Check(Marshal.SizeOf(typeof(Sized)) == 16, "size of struct");
        Check(Lookup(typeof(Sized), "B") == 8, "field from size query");
        Check(Lookup(typeof(Packet), "Enabled") == 2, "native bool alignment");
        Check(Lookup(typeof(Packet), "Letter") == 6, "native bool width");
        Check(Lookup(typeof(Packet), "Name") == 8, "UTF-16 width");
        try { Lookup(typeof(TokenOnly), "Number"); throw new Exception("unrooted"); }
        catch (NotSupportedException) { }
        try { Lookup(typeof(Packet), "Missing"); throw new Exception("missing"); }
        catch (ArgumentException ex) { Check(ex.ParamName == "fieldName", "missing field"); }
        try { Lookup(null, "Number"); throw new Exception("null type"); }
        catch (ArgumentNullException ex) { Check(ex.ParamName == "t", "type parameter"); }
        try { Lookup(typeof(Packet), ""); throw new Exception("empty"); }
        catch (ArgumentNullException ex) { Check(ex.ParamName == "fieldName", "name parameter"); }

        Check(Marshal.PtrToStructure(IntPtr.Zero, typeof(Packet)) == null, "null source");
        Check(Packet.Created == 0, "constructor called for null pointer");
        var packet = Packet.Create();
        IntPtr memory = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(packet, memory, false);
            try
            {
                var copy = (Packet)Marshal.PtrToStructure(memory, typeof(Packet));
                Check(Packet.Created == 2, "nonpublic constructor");
                Check(copy.Tag == 5 && copy.Enabled && copy.Letter == '风' && copy.Name == "winter", "round trip");
                Check(Marshal.PtrToStringUni(Marshal.ReadIntPtr(memory, 8)) == "winter", "native field ownership");
            }
            finally { Marshal.DestroyStructure(memory, typeof(Packet)); }
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    static int Main()
    {
        MainChecks();
        return 100;
    }
}
