using System;
using System.Threading;
using System.Threading.Tasks;
static void Check<T>(string name, T a, T b) {
 var ts1=new TaskCompletionSource<T>();
 var ts2=new TaskCompletionSource<T>();
 var all=Task.WhenAll(ts1.Task,ts2.Task);
 Console.WriteLine($"{name}:pending:{all.IsCompleted}");
 ts2.SetResult(b); ts1.SetResult(a);
 var vals=all.GetAwaiter().GetResult();
 Console.WriteLine($"{name}:{vals.GetType()}:{vals.Length}:{vals[0]}:{vals[1]}");
 var finished=Task.WhenAll(Task.FromResult(b),Task.FromResult(a)).GetAwaiter().GetResult();
 Console.WriteLine($"{name}:finished:{finished[0]}:{finished[1]}");
 Console.WriteLine($"{name}:empty:{Task.WhenAll(Array.Empty<Task<T>>()).GetAwaiter().GetResult().Length}");
}
Check("bool",true,false); Check("byte",(byte)0xff,(byte)0);
Check("sbyte",(sbyte)-128,(sbyte)127); Check("char",'中','A');
Check("short",(short)-32768,(short)32767); Check("ushort",(ushort)65535,(ushort)32768);
