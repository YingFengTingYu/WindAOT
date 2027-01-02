using System;
using System.Runtime.InteropServices;
uint u=0xdeadbeef; Console.WriteLine($"u:{Native.U(ref u):x8}:{u:x8}");
int i=-7654321; Console.WriteLine($"i:{Native.I(ref i)}:{i}");
Console.WriteLine($"out:{Native.Out(out u)}:{u:x8}");
static class Native {
 [DllImport("libmarshalprobe.so",EntryPoint="u32")] public static extern uint U([MarshalAs(UnmanagedType.U4)] ref uint n);
 [DllImport("libmarshalprobe.so",EntryPoint="i32")] public static extern int I([MarshalAs(UnmanagedType.I4)] ref int n);
 [DllImport("libmarshalprobe.so",EntryPoint="out32")] public static extern uint Out([MarshalAs(UnmanagedType.U4)] out uint n);
}
