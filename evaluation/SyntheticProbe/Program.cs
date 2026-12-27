using System.Runtime.CompilerServices;

Console.WriteLine(Check(new Cell<string>("abc", 7), new Cell<string>("abc", 7), new Cell<string>("def", 7)));
Console.WriteLine(Check(new Cell<object>("abc", 7), new Cell<object>("abc", 7), new Cell<object>("def", 7)));
Console.WriteLine(Check(new Cell<int>(10, 7), new Cell<int>(10, 7), new Cell<int>(20, 7)));
Console.WriteLine(Check(new Cell<Key>(new Key(9), 2), new Cell<Key>(new Key(9), 2), new Cell<Key>(new Key(2), 2)));
Console.WriteLine(Check(new Cell<Other>(new Other(9), 2), new Cell<Other>(new Other(9), 2), new Cell<Other>(new Other(2), 2)));
Console.WriteLine(Check(new Cell<double>(double.NaN, 2), new Cell<double>(double.NaN, 2), new Cell<double>(0d, 2)));
Console.WriteLine(Check(new Cell<double>(0d, 2), new Cell<double>(-0d, 2), new Cell<double>(0d, 3)));
Console.WriteLine(Check(new Cell<long?>(null, 2), new Cell<long?>(null, 2), new Cell<long?>(0, 2)));
Console.WriteLine(Check(new Cell<short?>(1, 2), new Cell<short?>(1, 2), new Cell<short?>(null, 2)));
Console.WriteLine(Check(new Cell<Override>(new Override(2), 7), new Cell<Override>(new Override(12), 7), new Cell<Override>(new Override(13), 7)));
Console.WriteLine(Check(new Nested<object>("abc", 17), new Nested<object>("abc", 17), new Nested<object>("abc", 18)));
Console.WriteLine(Check(new Nested<string>("abc", 17), new Nested<string>("abc", 17), new Nested<string>("abc", 18)));
Console.WriteLine(Check(new Nested<Key>(new Key(12), 17), new Nested<Key>(new Key(12), 17), new Nested<Key>(new Key(12), 18)));
Console.WriteLine(Check(new Nested<Other>(new Other(12), 17), new Nested<Other>(new Other(12), 17), new Nested<Other>(new Other(12), 18)));
object x = new Cell<string>("same", 4);
object y = new Cell<object>("same", 4);
if (x.GetType() == y.GetType() || x.Equals(y) || y.Equals(x) || x.Equals(null))
    throw new Exception("Closed type identity changed.");
Console.WriteLine(x.GetType().GetGenericArguments()[0].Name);
Console.WriteLine(y.GetType().GetGenericArguments()[0].Name);
var dict = new Dictionary<Cell<string>, int> { [new Cell<string>("abc", 4)] = 29 };
Console.WriteLine(dict[new Cell<string>("abc", 4)]);
Console.WriteLine(dict.ContainsKey(new Cell<string>("other", 4)));

object a = new Stamp<string>(3, "k");
object b = new Stamp<object>(3, "k");
object c = new Stamp<Key>(3, "k");
object d = new Stamp<Other>(3, "k");
object e = new Stamp<string[]>(3, "k");
object f = new Stamp<object[]>(3, "k");
Probe(a, new Stamp<string>(3, "k"), b);
Probe(b, new Stamp<object>(3, "k"), c);
Probe(c, new Stamp<Key>(3, "k"), d);
Probe(d, new Stamp<Other>(3, "k"), e);
Probe(e, new Stamp<string[]>(3, "k"), f);
Probe(f, new Stamp<object[]>(3, "k"), a);

[MethodImpl(MethodImplOptions.NoInlining)]
static void Probe(object first, object second, object incompatible)
{
    Func<object?, bool> eq = first.Equals;
    Func<int> hash = first.GetHashCode;
    if (!eq(second) || eq(incompatible) || eq(null) || hash() != second.GetHashCode() ||
        first.GetType() == incompatible.GetType())
        throw new Exception("Boxed identity or value changed.");
    Console.WriteLine(first.GetType().GetGenericArguments()[0].Name);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static bool Check<T>(T a, T b, T c) where T : struct
{
    object first = a;
    object second = b;
    Func<object?, bool> equals = first.Equals;
    Func<int> hash = first.GetHashCode;
    if (!first.Equals(second) || first.Equals(c) || hash() != second.GetHashCode() ||
        !equals(second) || equals(c) || !a.Equals(b) || a.Equals(c) || a.GetHashCode() != b.GetHashCode())
        throw new Exception("Invalid virtual, typed or delegated value operation.");
    if (Array.IndexOf(new[] { a, c }, b) != 0) throw new Exception("Invalid element equality.");
    return true;
}

readonly struct Cell<T>(T value, int tag)
{
    public readonly T Value = value;
    public readonly int Tag = tag;
}
readonly struct Nested<T>(T value, int tag)
{
    public readonly Cell<T> Inner = new(value, tag);
    public readonly bool Flag = true;
}
class Key(int id)
{
    public int Id = id;
    public override bool Equals(object? obj) => obj is Key k && k.Id == Id;
    public override int GetHashCode() => Id;
}
sealed class Other(int id) : Key(id);
readonly struct Override(int value)
{
    public int Value => value;
    public override bool Equals(object? obj) => obj is Override k && k.Value % 10 == Value % 10;
    public override int GetHashCode() => Value % 10;
}
readonly struct Stamp<T>(int number, object label)
{
    public readonly int Number = number;
    public readonly object Label = label;
}
