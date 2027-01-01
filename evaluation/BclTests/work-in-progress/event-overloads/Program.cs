using System;
using System.Threading;

static void Error(string label, Action call)
{
    try { call(); Console.WriteLine(label + ":no-exception"); }
    catch (ArgumentException e) { Console.WriteLine(label + ":"+e.GetType().Name+":"+e.ParamName); }
    catch (PlatformNotSupportedException e) { Console.WriteLine(label + ":" + e.GetType().Name+":"+e.Message); }
}
using (var a=new EventWaitHandle(true,EventResetMode.AutoReset,null)) Console.WriteLine($"three:{a.WaitOne(0)}:{a.WaitOne(0)}");
using (var b=new EventWaitHandle(true,EventResetMode.ManualReset,null,default(NamedWaitHandleOptions))) Console.WriteLine($"four-options:{b.WaitOne(0)}:{b.WaitOne(0)}");
using (var c=new EventWaitHandle(false,EventResetMode.AutoReset,null,out bool created)) { c.Set(); Console.WriteLine($"four-out:{created}:{c.WaitOne(0)}:{c.WaitOne(0)}"); }
using (var d=new EventWaitHandle(true,EventResetMode.ManualReset,null,default(NamedWaitHandleOptions),out bool created2)) Console.WriteLine($"five:{created2}:{d.WaitOne(0)}:{d.WaitOne(0)}");
Error("nonempty",()=>new EventWaitHandle(false,EventResetMode.AutoReset,"anything").Dispose());
Error("empty",()=>new EventWaitHandle(false,EventResetMode.AutoReset,"").Dispose());
Error("options",()=>new EventWaitHandle(false,EventResetMode.AutoReset,"anything",default(NamedWaitHandleOptions)).Dispose());
Error("out",()=>new EventWaitHandle(false,EventResetMode.AutoReset,"anything",out _).Dispose());
Error("five-named",()=>new EventWaitHandle(false,EventResetMode.AutoReset,"anything",default(NamedWaitHandleOptions),out _).Dispose());
Error("invalid-mode-first",()=>new EventWaitHandle(false,(EventResetMode)12345,"anything").Dispose());
