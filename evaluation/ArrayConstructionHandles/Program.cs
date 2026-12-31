using System;
using System.Runtime.CompilerServices;

static class Program
{
    struct Hidden { }
    struct Stored { }
    struct Used { }
    struct Direct { }
    struct Named { }
    sealed class Box<T> { }
    static Type s_hidden = typeof(Hidden);
    static Type s_used = typeof(Used);
    static Type s_named = typeof(Named);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Source() => typeof(Stored);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object Anchor<T>() => null;

    static int Main()
    {
        string generic = "", array = "", allocation = "", stored = "";
        var box = typeof(Box<>).MakeGenericType(s_hidden);
        var vector = s_hidden.MakeArrayType();
        if (vector.GetElementType() != s_hidden || box.GetGenericArguments()[0] != s_hidden)
            throw new Exception("incorrect type metadata");
        try { _ = box.TypeHandle; }
        catch (NotSupportedException e) { generic = e.Message; }
        try { _ = vector.TypeHandle; }
        catch (NotSupportedException e) { array = e.Message; }
        try { Array.CreateInstance(s_hidden, 1); }
        catch (NotSupportedException e) { allocation = e.Message; }
        Anchor<Stored[]>();
        typeof(Program).GetMethod(nameof(Anchor));
        var storedVector = Source().MakeArrayType();
        _ = storedVector.TypeHandle;
        try { Array.CreateInstance(Source(), 1); }
        catch (NotSupportedException e) { stored = e.Message; }
        if (!generic.Contains("Program+Box`1[Program+Hidden]") || !array.Contains("Program+Hidden[]")
            || !allocation.Contains("Program+Hidden[]") || !stored.Contains("Program+Stored[]"))
            throw new Exception($"missing type in diagnostic ({generic}, {array}, {allocation}, {stored})");
        var sample = new Used[1];
        if (s_used.MakeArrayType().TypeHandle.Value != sample.GetType().TypeHandle.Value
            || Array.CreateInstance(s_used, 1).GetType() != sample.GetType())
            throw new Exception("known array");
        var named = typeof(Named[]);
        if (Array.CreateInstance(s_named, 1).GetType() != named)
            throw new Exception("explicit array type");
        try
        {
            Array.CreateInstance(typeof(Direct), 1);
            throw new Exception("direct factory retained a value array");
        }
        catch (NotSupportedException e) when (e.Message.Contains("Program+Direct[]")) { }
        Console.WriteLine("PASS missing layouts and known array");
        return 100;
    }
}
