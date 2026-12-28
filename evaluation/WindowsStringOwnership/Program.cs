using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

static unsafe class Program
{
    [DllImport("ole32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int StringFromCLSID(in Guid clsid, out string text);
    [DllImport("ole32.dll", ExactSpelling = true)]
    static extern nint CoTaskMemRealloc(nint block, nuint bytes);
    [DllImport("ole32.dll", ExactSpelling = true)]
    static extern void CoTaskMemFree(nint block);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern nuint LocalSize(nint block);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern nint LocalFree(nint block);

    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
    }

    static void CheckAnsi(string? text)
    {
        Span<byte> scratch = stackalloc byte[32];
        scoped AnsiStringMarshaller.ManagedToUnmanagedIn marshaller = default;
        marshaller.FromManaged(text, scratch);
        try
        {
            byte* pointer = marshaller.ToUnmanaged();
            Check((text == null) == (pointer == null), "pointer");
            Check(AnsiStringMarshaller.ConvertToManaged(pointer) == text, "stack or heap");
        }
        finally
        {
            marshaller.Free();
        }
    }

    static void Main()
    {
        Check(Marshal.SystemDefaultCharSize == 2 && Marshal.SystemMaxDBCSCharSize > 0, "code page");
        CheckAnsi(null);
        CheckAnsi("");
        CheckAnsi("glGetString");
        CheckAnsi(new string('x', 120));
        Console.WriteLine("Marshal initialization and ANSI buffers passed");

        const string wide = "alpha 世界";
        nint local = Marshal.StringToHGlobalUni(wide);
        Check(LocalSize(local) >= (nuint)(wide.Length + 1) * 2, "LocalSize");
        local = Marshal.ReAllocHGlobal(local, 96);
        Check(Marshal.PtrToStringUni(local) == wide && LocalFree(local) == 0, "local reallocation");
        local = Marshal.AllocHGlobal(32);
        Check(LocalSize(local) >= 32, "local allocation");
        Marshal.FreeHGlobal(local);
        Marshal.ZeroFreeGlobalAllocUnicode(Marshal.StringToHGlobalUni(wide));
        Marshal.ZeroFreeGlobalAllocAnsi(Marshal.StringToHGlobalAnsi("ansi"));
        Marshal.FreeHGlobal(0);
        Console.WriteLine("Local allocator passed");

        nint co = Marshal.StringToCoTaskMemUTF8(wide);
        co = CoTaskMemRealloc(co, 96);
        Check(co != 0 && Marshal.PtrToStringUTF8(co) == wide, "native realloc");
        Marshal.FreeCoTaskMem(co);
        co = Marshal.AllocCoTaskMem(12);
        Marshal.WriteInt32(co, 42);
        co = Marshal.ReAllocCoTaskMem(co, 36);
        Check(Marshal.ReadInt32(co) == 42, "managed realloc");
        CoTaskMemFree(co);
        Marshal.ZeroFreeCoTaskMemUnicode(Marshal.StringToCoTaskMemUni(wide));
        Marshal.ZeroFreeCoTaskMemAnsi(Marshal.StringToCoTaskMemAnsi("narrow"));
        Marshal.ZeroFreeCoTaskMemUTF8(Marshal.StringToCoTaskMemUTF8(wide));
        Marshal.FreeCoTaskMem(0);
        Console.WriteLine("COM allocator passed");

        Guid id = new Guid("abcdef01-4567-4a93-93ab-ffbca7654321");
        for (int i = 0; i < 12; i++)
        {
            Check(StringFromCLSID(in id, out string text) == 0 && Guid.Parse(text) == id, "out string");
        }
        Console.WriteLine("Returned native strings passed");
    }
}
