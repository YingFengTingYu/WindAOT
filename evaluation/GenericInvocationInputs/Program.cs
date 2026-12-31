using System;
using System.Runtime.CompilerServices;

static class Program
{
    struct Key { }
    sealed class Item { }
    sealed class Owner<T>
    {
        public static Type Echo<U>() => typeof(U);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Invoke<T>(Type argument)
    {
        if (argument.IsValueType) throw new ArgumentException();
        var definition = typeof(Owner<T>).GetMethod(nameof(Owner<T>.Echo))!;
        return (Type)definition.MakeGenericMethod(argument).Invoke(null, null)!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Forward(Type argument) => Invoke<Key>(argument);

    static int Main()
    {
        if (Forward(typeof(Item)) != typeof(Item)) throw new Exception("forwarded input");
        if (Invoke<Key>(typeof(string)) != typeof(string)) throw new Exception("direct input");
        Console.WriteLine("PASS forwarded and direct generic invocations");
        return 100;
    }
}
