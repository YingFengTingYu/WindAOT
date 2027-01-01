using System;
using System.Threading;
static void ExpectException(string label, Action action)
{
    try { action(); Console.WriteLine(label+":none"); }
    catch(ArgumentException e) { Console.WriteLine(label+":"+e.GetType().Name+":"+e.ParamName+":"+e.Message); }
}
ExpectException("null-array",()=>CancellationTokenSource.CreateLinkedTokenSource((CancellationToken[])null).Dispose());
ExpectException("empty-array",()=>CancellationTokenSource.CreateLinkedTokenSource(Array.Empty<CancellationToken>()).Dispose());
ExpectException("empty-span",()=>CancellationTokenSource.CreateLinkedTokenSource(ReadOnlySpan<CancellationToken>.Empty).Dispose());
using (var a = new CancellationTokenSource())
using (var b = new CancellationTokenSource())
using (var c = new CancellationTokenSource())
{
    var tokens = new[]{a.Token, b.Token, c.Token};
    using var linked = CancellationTokenSource.CreateLinkedTokenSource((ReadOnlySpan<CancellationToken>)tokens);
    using var single = CancellationTokenSource.CreateLinkedTokenSource(((ReadOnlySpan<CancellationToken>)tokens).Slice(0,1));
    using var two = CancellationTokenSource.CreateLinkedTokenSource(((ReadOnlySpan<CancellationToken>)tokens).Slice(1,2));
    Console.WriteLine($"before:{linked.IsCancellationRequested}:{single.IsCancellationRequested}:{two.IsCancellationRequested}");
    b.Cancel();
    Console.WriteLine($"after-b:{linked.IsCancellationRequested}:{single.IsCancellationRequested}:{two.IsCancellationRequested}");
    a.Cancel(); Console.WriteLine($"after-a:{single.IsCancellationRequested}");
    using var already = CancellationTokenSource.CreateLinkedTokenSource((ReadOnlySpan<CancellationToken>)tokens);
    Console.WriteLine($"already:{already.IsCancellationRequested}");
    using var none = CancellationTokenSource.CreateLinkedTokenSource((ReadOnlySpan<CancellationToken>)new[]{CancellationToken.None});
    Console.WriteLine($"none:{none.IsCancellationRequested}");
}
