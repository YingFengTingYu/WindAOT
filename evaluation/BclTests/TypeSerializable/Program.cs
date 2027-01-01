using System;
using System.Collections.Generic;
[Serializable] class S {}
class N : S {}
[Serializable] struct V {}
struct W {}
enum E { A }
delegate void D();
interface I {}
class Generic<T> {}
class EnumConstraint<T> where T : Enum {}
class DelegateConstraint<T> where T : Delegate {}
class ClassConstraint<T> where T : S {}
class Program
{
    static void Print(Type t) => Console.WriteLine(t + ":" + t.IsSerializable + ":" + ((int)t.Attributes & 0x2000));
    static unsafe void Main()
    {
        Type[] tests = {typeof(object), typeof(string), typeof(int),typeof(IntPtr),typeof(decimal),typeof(DateTime),
            typeof(S),typeof(N),typeof(V),typeof(W),typeof(E),typeof(D),typeof(Delegate),typeof(Enum),typeof(I),
            typeof(int[]),typeof(N[]),typeof(int[,]),typeof(List<int>),typeof(Generic<>),typeof(int*), typeof(int*[]), typeof(Exception), typeof(InvalidOperationException), typeof(System.IO.IOException), typeof(System.Threading.CancellationToken), typeof(TimeSpan), typeof(Guid), typeof(DateTimeOffset), typeof(System.Text.StringBuilder), typeof(Type), typeof(System.Array),
            typeof(Generic<>).GetGenericArguments()[0],typeof(EnumConstraint<>).GetGenericArguments()[0],
            typeof(DelegateConstraint<>).GetGenericArguments()[0],typeof(ClassConstraint<>).GetGenericArguments()[0]};
        foreach(var t in tests) Print(t);
        try { Print(null!); } catch(NullReferenceException) {Console.WriteLine("null:NRE");}
    }
}
