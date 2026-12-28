using System.Reflection;
using System.Runtime.CompilerServices;

class Parent
{
    public int Value => 73;
    public U Echo<U>(U value) => value;
}

sealed class Derived : Parent { }

sealed class Container<T>
{
    public T Echo(T value) => value;
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static RuntimeMethodHandle Copy(RuntimeMethodHandle h)
    {
        var handles = new RuntimeMethodHandle[2];
        handles[1] = h;
        GC.Collect();
        return handles[1];
    }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    static void Invalid(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new Exception("Invalid handle accepted");
    }

    static void Main(string[] args)
    {
        var getter = typeof(Parent).GetProperty("Value")!.GetMethod!;
        var inherited = typeof(Derived).GetProperty("Value")!.GetMethod!;
        var handle = Copy(getter.MethodHandle);
        Check(handle.Value != 0 && handle.Equals(inherited.MethodHandle), "inherited handle");
        Check(handle.GetHashCode() == getter.MethodHandle.GetHashCode(), "hash");
        Check(RuntimeMethodHandle.FromIntPtr(RuntimeMethodHandle.ToIntPtr(handle)) == handle, "opaque identity");
        var recoveredGetter = MethodBase.GetMethodFromHandle(handle);
        Check(recoveredGetter == getter, "getter identity");
        bool strict = args.Length == 1 && args[0] == "--strict";
        if (strict)
            Check(ReferenceEquals(recoveredGetter, getter), "interned getter");
        var ctor = typeof(Parent).GetConstructor(Type.EmptyTypes)!;
        var recovered = (ConstructorInfo)MethodBase.GetMethodFromHandle(Copy(ctor.MethodHandle))!;
        Check(recovered == ctor && Equals(getter.Invoke(recovered.Invoke(null), null), 73), "constructor identity");
        if (strict)
        {
            Invalid(() => { _ = MethodBase.GetMethodFromHandle(default); });
            Invalid(() => { _ = MethodBase.GetMethodFromHandle(handle, typeof(string).TypeHandle); });
        }
        Console.WriteLine("Runtime method handles passed");

        var text = typeof(Container<string>).GetMethod("Echo")!;
        var other = typeof(Container<object>).GetMethod("Echo")!;
        var typed = Copy(text.MethodHandle);
        Check(text != other, "closed methods");
        if (strict)
            Invalid(() => { _ = MethodBase.GetMethodFromHandle(typed); });
        Check(MethodBase.GetMethodFromHandle(typed, typeof(Container<string>).TypeHandle) == text, "declaring owner");
        Check(MethodBase.GetMethodFromHandle(Copy(other.MethodHandle), typeof(Container<object>).TypeHandle) == other,
            "second declaring owner");
        var method = typeof(Parent).GetMethod("Echo")!;
        Check(MethodBase.GetMethodFromHandle(method.MethodHandle) == method, "generic definition handle");
        Console.WriteLine("Generic method handles passed");
    }
}
