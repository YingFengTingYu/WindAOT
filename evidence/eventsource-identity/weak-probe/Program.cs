using System;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Threading;
using System.Runtime.CompilerServices;
var permanent = new Named("WindAot.Live");
WeakReference? weakNamed=null,weakStamped=null;
var worker=new Thread(()=>{
 var a=new Named("WindAot.Weak.Named");
 var b=new Stamped();
 weakNamed = new WeakReference(a); weakStamped=new WeakReference(b);
 Console.WriteLine($"registered:{EventSource.GetSources().Any(x=>ReferenceEquals(x,a))}:{EventSource.GetSources().Any(x=>ReferenceEquals(x,b))}");
});
worker.Start();worker.Join();worker=null!;
for(int i=0;i<5;i++){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
Console.WriteLine($"weak:{weakNamed!.IsAlive}:{weakStamped!.IsAlive}");
Console.WriteLine($"registry:{EventSource.GetSources().Any(x=>x.Name=="WindAot.Weak.Named")}:{EventSource.GetSources().Any(x=>x.Name=="WindAot.Weak.Stamped")}");
Console.WriteLine($"keep:{EventSource.GetSources().Any(x=>ReferenceEquals(x,permanent))}");
permanent.Dispose(); GC.KeepAlive(permanent);
class Named(string name):EventSource(name);
[EventSource(Name="WindAot.Weak.Stamped")] class Stamped:EventSource;
