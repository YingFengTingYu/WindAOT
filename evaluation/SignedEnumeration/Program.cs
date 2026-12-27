using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

enum ByteCode : byte { Maximum = 255 }
enum IntCode : int { Negative = -1 }

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Observe<T>(IEnumerable<T> values, T expected)
    {
        try
        {
            IEnumerator<T> direct = values.GetEnumerator();
            Console.WriteLine(direct.GetType().Name);
            Console.WriteLine(direct.GetType().GetGenericArguments()[0] == typeof(T));
            Console.WriteLine(direct.MoveNext() && Equals(direct.Current, expected));
        }
        catch (Exception ex) { Console.WriteLine(ex.GetType().Name); }
        try
        {
            Func<IEnumerator<T>> run = values.GetEnumerator;
            var cursor = run();
            Console.WriteLine(cursor.GetType().Name);
            Console.WriteLine(cursor.GetType().GetGenericArguments()[0] == typeof(T));
            Console.WriteLine(cursor.MoveNext() && Equals(cursor.Current, expected));
        }
        catch (Exception ex) { Console.WriteLine(ex.GetType().Name); }
    }

    static void Main()
    {
        object ints = new int[] { -1 };
        object bytes = new ByteCode[] { ByteCode.Maximum };
        Console.WriteLine(ints is IEnumerable<uint>);
        Console.WriteLine(bytes is IEnumerable<sbyte>);
        Console.WriteLine(ints is IEnumerable<float>);
        Console.WriteLine(bytes is IEnumerable<bool>);
        Console.WriteLine(ints is IEnumerable<char>);
        Observe((IEnumerable<uint>)ints, uint.MaxValue);
        Observe((IEnumerable<IntCode>)ints, IntCode.Negative);
        Observe((IEnumerable<sbyte>)bytes, (sbyte)-1);
        // No uint[] or IntCode[] is allocated in this program. These calls
        // still need the slots of the requested interface.
        var view = (IList<uint>)ints;
        Console.WriteLine(view.Count == 1 && view[0] == uint.MaxValue);
        Console.WriteLine(view.IndexOf(uint.MaxValue) == 0 && view.Contains(uint.MaxValue));
        view[0] = 0xfffffffe;
        Console.WriteLine(((int[])ints)[0] == -2);
        view[0] = uint.MaxValue;
        Console.WriteLine(((IReadOnlyList<IntCode>)ints)[0] == IntCode.Negative);
        Console.WriteLine(((IList<sbyte>)bytes)[0] == -1);
        try
        {
            var method = typeof(IEnumerable<uint>).GetMethod("GetEnumerator")!;
            var cursor = (IEnumerator<uint>)method.Invoke(ints, null)!;
            Console.WriteLine(cursor.GetType().Name);
            Console.WriteLine(cursor.MoveNext() && cursor.Current == uint.MaxValue);
        }
        catch (Exception ex) { Console.WriteLine(ex.GetType().Name); }
    }
}
