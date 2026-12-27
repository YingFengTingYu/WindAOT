using System;
using System.Reflection;
using System.Runtime.CompilerServices;

// A single GVM family per type permits a repeated table. The mixed tables
// in Program exercise the ordinary encoding in the same image.
internal static class MethodRuns
{
    private abstract class Maker
    {
        public abstract object Create<T>(Request<T> request, object? state);
    }

    private sealed class Creator<TOwner> : Maker
    {
        public override object Create<T>(Request<T> request, object? state) => new Product<T>(request);
    }

    private static readonly Maker[] Receivers =
    {
        New<T00>(), New<T01>(), New<T02>(), New<T03>(), New<T04>(), New<T05>(), New<T06>(), New<T07>(),
        New<T08>(), New<T09>(), New<T10>(), New<T11>(), New<T12>(), New<T13>(), New<T14>(), New<T15>(),
        New<T16>(), New<T17>(), New<T18>(), New<T19>(), New<T20>(), New<T21>(), New<T22>(), New<T23>(),
        New<T24>(), New<T25>(), New<T26>(), New<T27>(), New<T28>(), New<T29>(), New<T30>(), New<T31>(),
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Maker New<T>()
    {
        var value = new Creator<T>();
        var method = value.GetType().GetMethod(nameof(Maker.Create))!;
        if (method.DeclaringType != value.GetType() || !method.IsGenericMethodDefinition)
            throw new Exception("Missing closed owner");
        return value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Check<T>()
    {
        var request = new Request<T>(4);
        var slot = typeof(Maker).GetMethod(nameof(Maker.Create))!.MakeGenericMethod(typeof(T));
        MethodInfo? previous = null;
        for (int i = 0; i < Receivers.Length; i++)
        {
            // The odd stride visits all receivers in a nonsequential order.
            var receiver = Receivers[(i * 17 + 9) & 31];
            var direct = (Product<T>)receiver.Create(request, null);
            var definition = receiver.GetType().GetMethod(nameof(Maker.Create))!;
            var method = definition.MakeGenericMethod(typeof(T));
            if (method.DeclaringType != receiver.GetType() || method.GetGenericArguments()[0] != typeof(T)
                || method.GetBaseDefinition().DeclaringType != typeof(Maker)
                || !ReferenceEquals(method, definition.MakeGenericMethod(typeof(T)))
                || method == previous || method.GetParameters()[0].ParameterType != typeof(Request<T>))
                throw new Exception("Changed reflected method identity or signature");
            var reflected = (Product<T>)method.Invoke(receiver, [request, null])!;
            var dispatched = (Product<T>)slot.Invoke(receiver, [request, null])!;
            if (i == 15) GC.Collect();
            if (!ReferenceEquals(request, direct.Value) || !ReferenceEquals(request, reflected.Value)
                || !ReferenceEquals(request, dispatched.Value))
                throw new Exception("Argument or target identity changed");
            previous = method;
        }
    }

    public static void CheckException()
    {
        var failing = Receivers[23].GetType().GetMethod(nameof(Maker.Create))!.MakeGenericMethod(typeof(T17));
        try
        {
            failing.Invoke(Receivers[23], [new Request<T17>(-1), null]);
            throw new Exception("Missing constructor exception");
        }
        catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { }
    }
}
