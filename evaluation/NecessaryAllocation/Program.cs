using System;
using System.Runtime.CompilerServices;

static class Program
{
    struct Left { public override int GetHashCode() => 27; }
    struct Right { public override int GetHashCode() => 39; }
    sealed class Entry<T> { }
    sealed class Key { }
    sealed class Used<T> { }
    sealed class Direct<T> { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Definition() => typeof(Entry<>);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type UsedDefinition() => typeof(Used<>);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object Anchor<T>() => null;

    static int Main()
    {
        if (RuntimeHelpers.GetUninitializedObject(typeof(Left?)).GetHashCode() != 27)
            throw new Exception("nullable dispatch");
        if (RuntimeHelpers.GetUninitializedObject(typeof(Right)).GetHashCode() != 39)
            throw new Exception("struct dispatch");
        Anchor<Entry<Key>>();
        typeof(Program).GetMethod(nameof(Anchor));
        var type = Definition().MakeGenericType(typeof(Key));
        _ = type.TypeHandle;
        try
        {
            RuntimeHelpers.GetUninitializedObject(type);
            throw new Exception("allocated from a necessary type handle");
        }
        catch (NotSupportedException e) when (e.Message.Contains(type.ToString())) { }
        var direct = typeof(Direct<>).MakeGenericType(typeof(Key));
        if (RuntimeHelpers.GetUninitializedObject(direct).GetType() != direct)
            throw new Exception("direct allocation");
        var used = UsedDefinition().MakeGenericType(typeof(Key));
        if (RuntimeHelpers.GetUninitializedObject(used).GetType() != new Used<Key>().GetType())
            throw new Exception("independently constructed type");
        Console.WriteLine("PASS type handles and uninitialized allocation");
        return 100;
    }
}
