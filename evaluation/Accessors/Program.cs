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

    private static void Main()
    {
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
