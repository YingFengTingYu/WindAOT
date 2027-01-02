using System;
using System.Runtime.InteropServices;
Console.WriteLine($"Linux:{OperatingSystem.IsLinux()}");
try { Console.WriteLine(Native.ObjC("NSApplication")); }
catch (DllNotFoundException) { Console.WriteLine("objc:DllNotFoundException"); }
try { Console.WriteLine(Native.CF(0, 0, 0)); }
catch (DllNotFoundException) { Console.WriteLine("cf:DllNotFoundException"); }
static class Native {
 [DllImport("/usr/lib/libobjc.dylib", EntryPoint="objc_getClass")] public static extern nint ObjC(string name);
 [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", EntryPoint="CFStringCreateWithCString")] public static extern nint CF(nint a,nint b,uint c);
}
