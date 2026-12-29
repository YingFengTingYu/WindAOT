using System.Collections;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace Dn2Cpp.Evaluation;

internal interface IReading
{
    int Read();
}

// No value constructor or direct box is needed to reach these overrides.
internal readonly struct Payload<T> : IReading
{
    public int Read() => 57;
    public override bool Equals(object? other) => other is Payload<T>;
    public override int GetHashCode() => 9127;
    public override string ToString() => "payload";
}

internal struct Unboxed : IReading
{
    public int Value;
    public readonly int Read() => throw new InvalidOperationException();
    public readonly override bool Equals(object? other) => throw new InvalidOperationException();
    public readonly override int GetHashCode() => throw new InvalidOperationException();
    public readonly override string ToString() => throw new InvalidOperationException();
}

internal static class Program
{
    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Unexpected array operation.");
    }

    private static void Inspect(object first, object second)
    {
        Check(first.Equals(second));
        Check(first.GetHashCode() == 9127);
        Check(first.ToString() == "payload");
        Check(((IReading)first).Read() == 57);
    }

    private static void Reads<T>()
    {
        Array values = new Payload<T>[1];
        Inspect(values.GetValue(0)!, values.GetValue(0)!);
    }

    private static void Choice(bool useFirst)
    {
        Array values = useFirst ? new Payload<char>[1] : new Payload<bool>[1];
        Inspect(values.GetValue(0)!, values.GetValue(0)!);
    }

    private static void Copies()
    {
        var result = new object[2];
        Array.Copy(new Payload<int>[2], result, 2);
        Check(!ReferenceEquals(result[0], result[1]));
        Inspect(result[0], result[1]);

        var contract = new IReading[2];
        Array.Copy(new Payload<long>[3], 1, contract, 0, 2);
        Inspect(contract[0], contract[1]);

        new Payload<byte>[2].CopyTo(result, 0);
        Inspect(result[0], result[1]);

        // With -p:PreciseArraysOnly=true none of the following operations
        // should retain any Unboxed method as an Object or interface target.
        var source = new Unboxed[2];
        source[1].Value = 83;
        var destination = new Unboxed[2];
        source.SetValue(null, 0);
        Array.Copy(source, destination, 2);
        Check(destination[1].Value == 83);
        source.CopyTo(destination, 0);
        Array.ConstrainedCopy(source, 0, destination, 0, 2);
        Check(destination[1].Value == 83);
        object before = result[0];
        try
        {
            Array.ConstrainedCopy(source, 0, result, 0, 2);
            throw new InvalidOperationException("ConstrainedCopy unexpectedly boxed the source.");
        }
        catch (ArrayTypeMismatchException) { Check(ReferenceEquals(before, result[0])); }
    }

#if !PRECISE_ARRAYS
    private sealed class Rows
    {
        public ImmutableArray<Rows[]> Values { get; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Stride<T>() => Unsafe.SizeOf<T>();

    private static void LayoutDispatch()
    {
        // The closed struct is known before lowering. Only the layout of Rows
        // supplies the runtime array element, whose box needs its own dictionary.
        Check(Stride<ImmutableArray<Rows[]>>() == IntPtr.Size);
        var cursor = ((IEnumerable)ImmutableArray.Create("item")).GetEnumerator();
        Check(cursor.MoveNext() && (string)cursor.Current == "item");
        CompareArrays(typeof(Rows).GetProperty(nameof(Rows.Values))!.PropertyType);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CompareArrays(Type element)
    {
        Array first = Array.CreateInstance(element, 1);
        Array second = Array.CreateInstance(element, 1);
        Check(((IStructuralEquatable)first).Equals(second, StructuralComparisons.StructuralEqualityComparer));
        Check(first.GetValue(0)!.GetType() == element);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OpaqueSource(Array source)
    {
        var destination = new object[2];
        Array.Copy(source, destination, 2);
        Inspect(destination[0], destination[1]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OpaqueDestination(Array destination) =>
        new Payload<short>[2].CopyTo(destination, 0);

    private static void Unknowns()
    {
        OpaqueSource(new Payload<uint>[2]);
        var result = new object[2];
        OpaqueDestination(result);
        Inspect(result[0], result[1]);
        Array.Copy(new Payload<decimal>[2], 0L, result, 0L, 2L);
        Inspect(result[0], result[1]);
        var matrix = new object[1, 2];
        Array.Copy(new Payload<float>[1, 2], matrix, 2);
        Inspect(matrix[0, 0], matrix[0, 1]);
    }

    private static void Current(Array values)
    {
        IEnumerator cursor = values.GetEnumerator();
        Check(cursor.MoveNext());
        Inspect(cursor.Current, cursor.Current);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FromFactory(Type type)
    {
        Array values = Array.CreateInstance(type, 1);
        Inspect(values.GetValue(0)!, values.GetValue(0L)!);
    }

    private static async Task ReadAsync<T>()
    {
        int n = await Task.FromResult(1);
        Array later = new Payload<T>[n];
        Inspect(later.GetValue(0)!, later.GetValue(0)!);
    }

    private static void DynamicReads()
    {
        Array nullable = new Payload<sbyte>?[] { null, new Payload<sbyte>() };
        Check(nullable.GetValue(0) == null);
        Inspect(nullable.GetValue(1)!, nullable.GetValue(1)!);
        Array md = new Payload<double>[1, 1];
        Inspect(md.GetValue(0, 0)!, md.GetValue(new int[] { 0, 0 })!);
        Array rank3 = new Payload<ushort>[1, 1, 1];
        Inspect(rank3.GetValue(0, 0, 0)!, rank3.GetValue(new long[] { 0, 0, 0 })!);
        Array shifted = Array.CreateInstance(typeof(Payload<DateTime>), new[] { 1, 1 }, new[] { 4, -2 });
        Inspect(shifted.GetValue(4, -2)!, shifted.GetValue(new int[] { 4, -2 })!);
        FromFactory(typeof(Payload<Guid>));
        Current(new Payload<nint>[1]);
        Current(new Payload<nuint>[1, 1]);
        ReadAsync<ulong>().GetAwaiter().GetResult();
    }

    private static void Library(Array values, string expected)
    {
        object first = values.GetValue(0)!;
        object second = values.GetValue(1)!;
        Check(first.Equals(second) && first.GetHashCode() == second.GetHashCode());
        Check(first.ToString() == expected);
    }
#endif

    private static void Main()
    {
        Copies();
        Console.WriteLine("array copies");
        Choice(true);
        Choice(false);
        Reads<string>();
        Reads<object>();
        Console.WriteLine("typed array reads");
#if !PRECISE_ARRAYS
        Unknowns();
        DynamicReads();
        LayoutDispatch();
        Console.WriteLine("dynamic array reads");
        Library(new KeyValuePair<int, int>[2], "[0, 0]");
        Library(new ValueTuple<int, int>[2], "(0, 0)");
        Library(new Guid[2], "00000000-0000-0000-0000-000000000000");
        Library(new TimeSpan[2], "00:00:00");
        Console.WriteLine("framework array reads");
#endif
    }
}
