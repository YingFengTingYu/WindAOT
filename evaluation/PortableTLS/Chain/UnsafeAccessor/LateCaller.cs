using System;
using System.Runtime.CompilerServices;
class Program {
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    [return: UnsafeAccessorType("LateBinding.HiddenTarget, LateTargets")]
    private static extern object Create(int x);
    [UnsafeAccessor(UnsafeAccessorKind.Method,Name="Add")]
    private static extern int Add([UnsafeAccessorType("LateBinding.HiddenTarget, LateTargets")] object o,int x);
    static void Main() { if(Add(Create(17),25)!=42)throw new Exception("late binding"); Console.WriteLine("PASS cross-assembly late-bound constructor and method"); }
}
