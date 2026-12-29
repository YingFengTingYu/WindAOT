using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;

internal sealed class Model
{
    private readonly int initial;
    private List<string> words = new();
    private Model(int n) { initial = n; words.Add("constructor"); }
    private Model(string value) { initial = value.Length; }
    private int Compute(int offset) => initial + offset;
    private int Compute(uint offset) => initial - (int)offset;
    private static string Select(int code) => code == 2 ? "two" : "other";
    public string Last() => words[^1];
    private void Add(string word) => words.Add(word);
}

internal static class Hidden
{
    private static string Append(string first, string second) => first + "/" + second;
}

internal readonly struct Item
{
    public readonly long Value;
    private Item(long value) => Value = value + 1;
}

internal sealed class Storage
{
    private Model[] entries = [];
    internal Model First() => entries[0];
}

internal struct Counter
{
    private int value;
    public Counter(int n) => value = n;
    public readonly int Value => value;
}

internal ref struct Window
{
    private Span<char> chars;
    public Window(Span<char> data) => chars = data;
    public readonly char First => chars[0];
}

internal static class Program
{
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern Model Make(int n);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern Item MakeItem(long n);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Compute")]
    private static extern int Value(Model receiver, int n);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Compute")]
    private static extern int Value(Model receiver, uint n);

    [UnsafeAccessor(UnsafeAccessorKind.Method)]
    private static extern void Add(Model receiver, string word);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod)]
    private static extern string Select(Model? unused, int code);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "Append")]
    private static extern string Cat([UnsafeAccessorType("Hidden, Accessors")] object? marker, string a, string b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "words")]
    private static extern ref List<string> Data(Model receiver);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "entries")]
    private static extern ref Model[] Entries([UnsafeAccessorType("Storage, Accessors")] object receiver);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "MemberwiseClone")]
    private static extern object Clone(object value);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "value")]
    private static extern ref int Count(ref Counter value);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "chars")]
    private static extern ref Span<char> Chars(ref Window value);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_pos")]
    private static extern ref int Position(ref DefaultInterpolatedStringHandler handler);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_arrayToReturnToPool")]
    private static extern ref char[]? Owner(ref DefaultInterpolatedStringHandler handler);

    private sealed class Formatter : IFormatProvider, ICustomFormatter
    {
        public object? GetFormat(Type? type) => type == typeof(ICustomFormatter) ? this : null;
        public string Format(string? format, object? arg, IFormatProvider? provider) =>
            ReferenceEquals(provider, this) ? format + "/" + arg : throw new InvalidOperationException();
    }

    private static void ValueFields()
    {
        var counter = new Counter(5);
        var copy = counter;
        ref int value = ref Count(ref counter);
        value += 3;
        Console.WriteLine(counter.Value == 8 && copy.Value == 5);

        Span<char> storage = stackalloc char[3];
        var window = new Window(storage);
        Chars(ref window)[0] = 'A';
        Console.WriteLine(window.First == 'A' && storage[0] == 'A');

        var stack = new DefaultInterpolatedStringHandler(0, 1, null, storage);
        stack.AppendLiteral("AB");
        Console.WriteLine(Owner(ref stack) == null && storage[1] == 'B');
        Position(ref stack) = 1;
        stack.AppendFormatted(9);
        Console.WriteLine(stack.ToStringAndClear());
        Console.WriteLine(Owner(ref stack) == null && Position(ref stack) == 0);

        // Detach the rented array, let the handler grow it, then transfer
        // ownership of the *replacement* through the original field reference.
        char[] first = ArrayPool<char>.Shared.Rent(16);
        var h = new DefaultInterpolatedStringHandler(0, 1, CultureInfo.InvariantCulture, first);
        ref char[]? owner = ref Owner(ref h);
        ref int position = ref Position(ref h);
        owner = first;
        h.AppendLiteral("xy");
        Console.WriteLine(position == 2 && first[0] == 'x' && first[1] == 'y');
        int length = first.Length;
        h.AppendLiteral(new string('z', length));
        GC.Collect();
        Console.WriteLine(!ReferenceEquals(first, owner) && position == length + 2);
        position = 2;
        h.AppendFormatted(7, "D4");
        char[] last = owner!;
        owner = null;
        Console.WriteLine(new string(last, 0, position));
        Console.WriteLine(h.ToStringAndClear());
        Console.WriteLine(owner == null && position == 0);
        ArrayPool<char>.Shared.Return(last);

        var ordinary = new DefaultInterpolatedStringHandler(2, 0);
        Console.WriteLine(Owner(ref ordinary) is not null);
        ordinary.AppendLiteral("OK");
        Console.WriteLine(ordinary.ToStringAndClear());
        Console.WriteLine(Owner(ref ordinary) == null && Position(ref ordinary) == 0);
        Console.WriteLine($"plain={counter.Value:D2}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"value={counter.Value:D2}"));
        Console.WriteLine(string.Create(new Formatter(), storage, $"custom={counter.Value:X2}"));
        Console.WriteLine(storage.TryWrite($"{counter.Value:X2}", out int written));
        Console.WriteLine(new string(storage[..written]));
        Console.WriteLine(storage.TryWrite($"too long {counter.Value}", out written));
        Console.WriteLine(written);
    }

    private static void Main()
    {
        InitAccessors.Run();
        NamedAccessors.Run();
        ValueFields();
        var model = Make(41);
        Console.WriteLine(MakeItem(1234567890123).Value);
        var storage = new Storage();
        Entries(storage) = [model];
        GC.Collect();
        Console.WriteLine(ReferenceEquals(storage.First(), model));
        Console.WriteLine(model.Last());
        Console.WriteLine(Value(model, 2));
        Console.WriteLine(Value(model, 2u));
        Console.WriteLine(Select(null, 2));
        Console.WriteLine(Cat(null, "a", "b"));
        Add(model, "second");
        Console.WriteLine(Data(model)[1]);
        Data(model) = ["new"];
        GC.Collect();
        Console.WriteLine(model.Last());
        Func<Model, int, int> bound = Value;
        Console.WriteLine(bound(model, -4));
        var copy = (Model)Clone(model);
        Console.WriteLine(!ReferenceEquals(copy, model) && ReferenceEquals(Data(copy), Data(model)));
        object box = 12345;
        object clone = Clone(box);
        Console.WriteLine(!ReferenceEquals(box, clone) && (int)clone == 12345);
        try { Console.WriteLine(Value(null!, 0)); }
        catch (NullReferenceException) { Console.WriteLine("method null"); }
        try { Console.WriteLine(Data(null!).Count); }
        catch (NullReferenceException) { Console.WriteLine("field null"); }
    }
}
