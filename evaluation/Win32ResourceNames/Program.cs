using System;
using System.Runtime.InteropServices;

static unsafe class Program
{
    [DllImport("kernel32", ExactSpelling = true)]
    static extern nint FindResourceExW(nint module, char* type, char* name, ushort language);
    [DllImport("kernel32")]
    static extern uint SizeofResource(nint module, nint resource);
    [DllImport("kernel32")]
    static extern nint LoadResource(nint module, nint resource);
    [DllImport("kernel32")]
    static extern byte* LockResource(nint handle);

    static void Check(char* type, char* name, ushort language, params byte[] bytes)
    {
        nint resource = FindResourceExW(0, type, name, language);
        if (resource == 0 || SizeofResource(0, resource) != bytes.Length)
            throw new Exception("Missing or truncated resource");
        byte* ptr = LockResource(LoadResource(0, resource));
        for (int i = 0; i < bytes.Length; i++)
            if (ptr == null || ptr[i] != bytes[i])
                throw new Exception("Unexpected resource data");
    }

    static int Main()
    {
        fixed (char* type = "TYPE", alpha = "ALPHA", name = "例", entry = "ENTRY")
        {
            Check(type, alpha, 0x0409, 120, 121, 122);
            Check(type, alpha, 0x0809, 120, 121);
            Check(type, (char*)7, 0x0409, 0xd2, 4);
            Check(type, name, 0x0409, 64, 0);
            Check((char*)301, entry, 0x0409, 5, 0);
            Check((char*)302, (char*)6, 0x0409, 19, 0);
        }
        return 100;
    }
}
