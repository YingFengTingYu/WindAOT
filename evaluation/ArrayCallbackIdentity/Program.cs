using System.Reflection;
using System.Runtime.CompilerServices;

enum Code : byte { A = 9, B = 21 }
readonly record struct Packet(int Number);
sealed class Unused { }

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Bound<T>(IEnumerable<T> input)
    {
        Func<IEnumerator<T>> f = input.GetEnumerator;
        var method = f.Method;
        Console.WriteLine(method.Name);
        Console.WriteLine(method.DeclaringType!.Name);
        var arguments = method.GetGenericArguments();
        Console.WriteLine(arguments.Length == 1 && arguments[0] == typeof(T));
        var cursor = f();
        var test = cursor.GetType().GetGenericArguments();
        Console.WriteLine(test.Length == 1 && test[0] == typeof(T));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check<T>(T[] data, MethodInfo slot)
    {
        Console.WriteLine(typeof(T).Name);
        var cursor = (IEnumerator<T>)slot.Invoke(data, null)!;
        var delegated = (Func<IEnumerator<T>>)slot.CreateDelegate(typeof(Func<IEnumerator<T>>), data);
        Console.WriteLine(cursor.GetType().Name);
        Console.WriteLine(cursor.GetType() == delegated().GetType());
        Console.WriteLine(ReferenceEquals(cursor, delegated()) == (data.Length == 0));
        try { _ = cursor.Current; Console.WriteLine("bad"); }
        catch (Exception e) { Console.WriteLine(e.GetType().Name); }
        Console.WriteLine(cursor.MoveNext() == (data.Length > 0));
        if (data.Length != 0)
        {
            Console.WriteLine(Equals(cursor.Current, data[0]));
            Console.WriteLine(!cursor.MoveNext());
        }
        try { _ = cursor.Current; Console.WriteLine("bad"); }
        catch (Exception e) { Console.WriteLine(e.GetType().Name); }
    }

    static void Main()
    {
        Bound<int>(new int[] { 42 });
        Bound<Code>(new Code[] { Code.A });
        Bound<string>(new string[] { "x" });
        Bound<object>(new string[] { "x" });
        Bound<object>(Array.Empty<Unused>());
        var ints = typeof(IEnumerable<int>).GetMethod("GetEnumerator")!;
        var codes = typeof(IEnumerable<Code>).GetMethod("GetEnumerator")!;
        var packets = typeof(IEnumerable<Packet>).GetMethod("GetEnumerator")!;
        Check<int>([91], ints);
        Check<int>([], ints);
        Check<Code>([Code.A], codes);
        Check<Code>([], codes);
        Check<Packet>([new Packet(154)], packets);
        Check<Packet>([], packets);
    }
}
