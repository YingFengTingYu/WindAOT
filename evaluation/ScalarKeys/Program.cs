using System.Runtime.CompilerServices;

// Exercise the scalar EqualityComparer<T>.Default calls emitted for
// records. A collision must not turn equality into hash comparison.
var map = new Dictionary<Position, int>();
var set = new HashSet<Position>();
var comparer = EqualityComparer<Position>.Default;
for (int i = -256; i <= 256; ++i)
{
    var key = new Position(i, ~i, (i & 1) == 0);
    var copy = key with { Y = ~i };
    if (!set.Add(key) || set.Add(copy) || !map.TryAdd(copy, i) || map[key] != i
        || !comparer.Equals(key, copy) || comparer.GetHashCode(key) != copy.GetHashCode()
        || key.Equals(copy with { Enabled = !key.Enabled }))
        throw new Exception("Incorrect scalar key lookup");
}

var collisions = new HashSet<Position>(new CollidingComparer());
foreach (var key in map.Keys)
    if (!collisions.Add(key) || !collisions.Contains(key))
        throw new Exception("Lost a distinct key");
if (!collisions.SetEquals(set)) throw new Exception("Different key sets");

var narrow = new NarrowKey(sbyte.MinValue, char.MaxValue, ulong.MaxValue);
var same = narrow with { Code = '\uffff' };
if (!same.Equals(narrow) || same.GetHashCode() != narrow.GetHashCode()
    || same.Equals(narrow with { Delta = sbyte.MaxValue })
    || same.Equals(narrow with { Code = (char)0 })
    || same.Equals(narrow with { Id = uint.MaxValue }))
    throw new Exception("Narrow or high-word field lost");

var token = new Token(char.MaxValue, ulong.MaxValue, long.MinValue);
if (!token.Matches(token) || token.Matches(token with { Id = 1 })
    || !Compare(new Pair<string?>(null, 7), new Pair<string?>(null, 7))
    || Compare(new Pair<string?>("left", 7), new Pair<string?>("right", 7))
    || !Compare(new Pair<double>(double.NaN, 0), new Pair<double>(double.NaN, 0)))
    throw new Exception("Incorrect field comparison");
Console.WriteLine("Scalar key lookups passed");

static bool Compare<T>(Pair<T> left, Pair<T> right) =>
    EqualityComparer<Pair<T>>.Default.Equals(left, right);

readonly record struct Position(int X, int Y, bool Enabled);
readonly record struct NarrowKey(sbyte Delta, char Code, ulong Id);
readonly record struct Pair<T>(T Value, int Index);
readonly record struct Token(char Code, ulong Id, long Balance)
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Matches(Token other) =>
        EqualityComparer<char>.Default.Equals(Code, other.Code)
        && EqualityComparer<ulong>.Default.Equals(Id, other.Id)
        && EqualityComparer<long>.Default.Equals(Balance, other.Balance);
}

sealed class CollidingComparer : IEqualityComparer<Position>
{
    public bool Equals(Position left, Position right) => left == right;
    public int GetHashCode(Position key) => 1;
}
