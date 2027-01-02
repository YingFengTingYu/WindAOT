#pragma warning disable 0618
using System;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using var ev = new ManualResetEvent(false);
WaitHandle wh = ev;
var safe = wh.SafeWaitHandle;
Console.WriteLine("live:"+ (wh.Handle != (IntPtr)(-1)) + ":" + (wh.Handle == safe.DangerousGetHandle()));
Console.WriteLine("stable:"+ (wh.Handle == wh.Handle));
wh.SafeWaitHandle = null;
Console.WriteLine("cleared:"+wh.Handle);
try{wh.WaitOne(0); Console.WriteLine("wait:returned");}catch(Exception e){Console.WriteLine("wait:"+e.GetType().Name);}
wh.SafeWaitHandle=safe;
Console.WriteLine("restored:"+ (wh.Handle == safe.DangerousGetHandle()));
wh.SafeWaitHandle = new SafeWaitHandle(IntPtr.Zero,false);
Console.WriteLine("explicit-zero:"+wh.Handle);
wh.SafeWaitHandle = safe;
safe.Close();
Console.WriteLine("closed:"+ (wh.Handle == safe.DangerousGetHandle()));
