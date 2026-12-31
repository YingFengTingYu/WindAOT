using System;
using System.Runtime.CompilerServices;

static class Program
{
    struct Key { }
    sealed class Item { }
    sealed class Owner<T>
    {
        public static Type Echo<U>() => typeof(U);
        public static Type Current() => typeof(T);
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Other() => 31;
    }

    static Type s_hidden = typeof(Owner<double>);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Invoke<T>(Type argument)
    {
        if (argument.IsValueType) throw new ArgumentException();
        var definition = typeof(Owner<T>).GetMethod(nameof(Owner<T>.Echo))!;
        return (Type)definition.MakeGenericMethod(argument).Invoke(null, null)!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Forward(Type argument) => Invoke<Key>(argument);

    static int Main(string[] args)
    {
        if (Forward(typeof(Item)) != typeof(Item)) throw new Exception("forwarded input");
        if (Invoke<Key>(typeof(string)) != typeof(string)) throw new Exception("direct input");
        Console.WriteLine("PASS forwarded and direct generic invocations");
        typeof(Owner<object>).GetMethod(nameof(Owner<object>.Current));
        if (Owner<double>.Current() != typeof(double) || Owner<double>.Other() != 31) throw new Exception("direct");
        if ((Type)s_hidden.GetMethod(nameof(Owner<double>.Current))!.Invoke(null, null)! != typeof(double))
            throw new Exception("shared definition");
        if ((s_hidden.GetMethod(nameof(Owner<double>.Other)) != null) != (args.Length != 0))
            throw new Exception("unrelated method");
        Console.WriteLine("PASS shared method definition");
        return 100;
    }
}
