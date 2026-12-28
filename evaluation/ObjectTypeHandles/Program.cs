using System.Runtime.CompilerServices;

class Base { }
sealed class Derived : Base { }
sealed class Box<T> { }
readonly struct Pair<T> { }

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static RuntimeTypeHandle Read<T>(T value) => Type.GetTypeHandle(value!);

    static void Check<T>(T value, Type expected)
    {
        RuntimeTypeHandle handle = Read(value);
        if (handle.Value == IntPtr.Zero || handle.Value != expected.TypeHandle.Value ||
            Type.GetTypeFromHandle(handle) != expected)
            throw new InvalidOperationException("Unexpected runtime type handle");
    }

    static void Main()
    {
        Check(new object(), typeof(object));
        Check<object>("word", typeof(string));
        Check<Base>(new Derived(), typeof(Derived));
        Check<object>(17, typeof(int));
        Check(42L, typeof(long));
        Check<int?>(23, typeof(int));
        Check(new Pair<int>(), typeof(Pair<int>));
        Check<object>(new Pair<string>(), typeof(Pair<string>));
        Check(new Box<string>(), typeof(Box<string>));
        Check(new Box<object>(), typeof(Box<object>));
        if (Read(new Box<object>()).Value == Read(new Box<string>()).Value)
            throw new InvalidOperationException("Closed generic handles aliased");
        Console.WriteLine("runtime type handles");
        try
        {
            Read<object?>(null);
            throw new InvalidOperationException("Missing null check");
        }
        catch (ArgumentNullException ex)
        {
            if (ex.ParamName != "o") throw;
            Console.WriteLine(ex.ParamName);
        }
    }
}
