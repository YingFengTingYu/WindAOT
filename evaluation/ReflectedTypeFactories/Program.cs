using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    sealed class Leaf { }
    sealed class Box<T> { }
    sealed class Created<T>
    {
        public int Value;
        public Created() { Value = 42; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Definition() => typeof(Created<>);

    // No interface implementation or direct call keeps these bodies alive.
    static class Factory
    {
        public static Type Shape<T>() => typeof(T[,,]);
        public static object Allocate<T>() => new T[1, 1, 1];
        public static Type Element<T>() => typeof(T);
        public static Type Pair<T, U>() => typeof(KeyValuePair<T, U>);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Wrapped<T>() => typeof(Box<T>[]);

    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static int Main()
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        static Type Local() => typeof(Leaf);

        var shape = typeof(Factory).GetMethod(nameof(Factory.Shape))!.MakeGenericMethod(Local());
        Check((Type)shape.Invoke(null, Array.Empty<object>())! == typeof(Leaf[,,]), "local type source");
        var allocate = typeof(Factory).GetMethod(nameof(Factory.Allocate))!.MakeGenericMethod(Local());
        Check(allocate.Invoke(null, null) is Leaf[,,], "rectangular construction");
        Type closed = Definition().MakeGenericType(Local());
        Check(((Created<Leaf>)RuntimeHelpers.GetUninitializedObject(closed)).Value == 0, "skip constructor");
        Check(((Created<Leaf>)Activator.CreateInstance(closed)!).Value == 42, "activated open definition");
        var external = typeof(Factory).GetMethod(nameof(Factory.Element))!.MakeGenericMethod(Types<int>.Get());
        Check((Type)external.Invoke(null, null)! == typeof(int), "external closed owner");
        var wrapped = typeof(Factory).GetMethod(nameof(Factory.Element))!.MakeGenericMethod(Wrapped<Leaf>());
        Check((Type)wrapped.Invoke(null, null)! == typeof(Box<Leaf>[]), "array of constructed types");
        var pair = typeof(Factory).GetMethod(nameof(Factory.Pair))!.MakeGenericMethod(Types<Leaf>.Get(), Wrapped<int>());
        Check((Type)pair.Invoke(null, null)! == typeof(KeyValuePair<Leaf, Box<int>[]>), "two independent producers");
        return 100;
    }
}
