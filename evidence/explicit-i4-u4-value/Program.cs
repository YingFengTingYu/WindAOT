using System;
using System.Runtime.InteropServices;
Console.WriteLine($"uu:{Native.UU(0xdeadbeef):x8}");
Console.WriteLine($"iu:{Native.IU(unchecked((int)0xdeadbeef)):x8}");
Console.WriteLine($"ii:{Native.II(unchecked((int)0xdeadbeef)):x8}");
Console.WriteLine($"ui:{Native.UI(0xdeadbeef):x8}");
static class Native {
 [DllImport("libmarshalprobe.so",EntryPoint="u32value")] [return:MarshalAs(UnmanagedType.U4)] public static extern uint UU([MarshalAs(UnmanagedType.U4)] uint n);
 [DllImport("libmarshalprobe.so",EntryPoint="u32value")] [return:MarshalAs(UnmanagedType.U4)] public static extern int IU([MarshalAs(UnmanagedType.U4)] int n);
 [DllImport("libmarshalprobe.so",EntryPoint="i32value")] [return:MarshalAs(UnmanagedType.I4)] public static extern int II([MarshalAs(UnmanagedType.I4)] int n);
 [DllImport("libmarshalprobe.so",EntryPoint="i32value")] [return:MarshalAs(UnmanagedType.I4)] public static extern uint UI([MarshalAs(UnmanagedType.I4)] uint n);
}
