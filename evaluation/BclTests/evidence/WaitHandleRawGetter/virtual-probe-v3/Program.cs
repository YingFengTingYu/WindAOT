using System;
using System.Threading;
using Microsoft.Win32.SafeHandles;
#pragma warning disable 0618
using var ordinary=new ManualResetEvent(false);
using var derived=new Derived();
WaitHandle a=ordinary,b=derived;
Console.WriteLine("plain:"+ (a.Handle==a.SafeWaitHandle.DangerousGetHandle()));
Console.WriteLine("override:"+ (b.Handle==(IntPtr)12345));
Console.WriteLine("derived:"+ (derived.Handle==(IntPtr)12345));
Console.WriteLine("base:"+ (derived.BaseValue==derived.SafeWaitHandle.DangerousGetHandle()));
class Derived:WaitHandle {
 public override IntPtr Handle => (IntPtr)12345;
 public IntPtr BaseValue => base.Handle;
}
