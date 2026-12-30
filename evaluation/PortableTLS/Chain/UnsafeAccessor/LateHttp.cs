using System;
using System.Runtime.CompilerServices;
class Program {
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    [return: UnsafeAccessorType("System.Net.Http.SocketsHttpHandler, System.Net.Http")]
    private static extern object Create();
    [UnsafeAccessor(UnsafeAccessorKind.Method,Name="get_AllowAutoRedirect")]
    private static extern bool Get([UnsafeAccessorType("System.Net.Http.SocketsHttpHandler, System.Net.Http")] object h);
    [UnsafeAccessor(UnsafeAccessorKind.Method,Name="set_AllowAutoRedirect")]
    private static extern void Set([UnsafeAccessorType("System.Net.Http.SocketsHttpHandler, System.Net.Http")] object h,bool v);
    static void Main() { using var h=(IDisposable)Create(); if(!Get(h))throw new Exception("default value"); Set(h,false); if(Get(h))throw new Exception("setter"); Console.WriteLine("PASS genuine framework Http constructor/getter/setter"); }
}
