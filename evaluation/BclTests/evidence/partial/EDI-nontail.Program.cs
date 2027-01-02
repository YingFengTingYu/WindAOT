using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
class Program
{
    static int cleanup;
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ThrowOriginal(Exception ex) => throw ex;
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ThrowFirst(ExceptionDispatchInfo edi) { try { edi.Throw(); } finally { Interlocked.Increment(ref cleanup); } }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ThrowSecond(ExceptionDispatchInfo edi) { try { edi.Throw(); } finally { Interlocked.Increment(ref cleanup); } }
    static int Count(string text,string find) => text.Split(find).Length-1;
    static void Main()
    {
        var original = new InvalidOperationException("writer");
        ExceptionDispatchInfo? captured = null;
        try { ThrowOriginal(original); }
        catch(Exception e) { captured=ExceptionDispatchInfo.Capture(e); Console.WriteLine($"Capture:{ReferenceEquals(e, original)}:{e.StackTrace!.Contains(nameof(ThrowOriginal))}"); }
        try { ThrowFirst(captured!); }
        catch(Exception e) { var t=e.StackTrace!; Console.WriteLine($"First:{ReferenceEquals(e,original)}:{e.Message}:{t.Contains(nameof(ThrowOriginal))}:{t.Contains(nameof(ThrowFirst))}:{Count(t,"End of stack trace from previous location")}"); }
        try { ThrowSecond(captured!); }
        catch(Exception e) { var t=e.StackTrace!; Console.WriteLine($"Second:{ReferenceEquals(e,original)}:{t.Contains(nameof(ThrowOriginal))}:{t.Contains(nameof(ThrowFirst))}:{t.Contains(nameof(ThrowSecond))}:{Count(t,"End of stack trace from previous location")}"); }
        var clean=ExceptionDispatchInfo.Capture(new InvalidOperationException("clean"));
        try { ThrowFirst(clean); }
        catch(Exception e) { var t=e.StackTrace!; Console.WriteLine($"Clean:{t.Contains(nameof(ThrowOriginal))}:{t.Contains(nameof(ThrowFirst))}:{Count(t,"End of stack trace from previous location")}"); }
    }
}
