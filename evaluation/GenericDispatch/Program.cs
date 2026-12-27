using System.Reflection;
using System.Runtime.CompilerServices;

// Cross a family of closed receivers with independently closed virtual calls.
var receivers = new List<Visitor>();
Add<int>(receivers);
Add<byte>(receivers);
Add<long>(receivers);
Add<double>(receivers);
Add<string>(receivers);
Add<object>(receivers);
Add<Guid>(receivers);
Add<decimal>(receivers);

MethodInfo method = typeof(Visitor).GetMethod(nameof(Visitor.Read))!.MakeGenericMethod(typeof(int));
int checksum = 0;
foreach (Visitor visitor in receivers)
{
    int value = Visit<int>(visitor) + Visit<byte>(visitor) + Visit<long>(visitor) + Visit<double>(visitor)
        + Visit<string>(visitor) + Visit<object>(visitor) + Visit<Guid>(visitor) + Visit<decimal>(visitor);
    Func<int, int> get = visitor.Read<int>;
    Func<int, int> same = visitor.Read<int>;
    Func<int, int> other = visitor.Read<uint>;
    Func<int, int> subtract = visitor.Subtract<int>;
    int result = get(41);
    if (get != same || get == other || get == subtract || get.Method.DeclaringType != visitor.GetType()
        || get.Method.GetGenericArguments()[0] != typeof(int) || other.Method.GetGenericArguments()[0] != typeof(uint)
        || (int)method.Invoke(visitor, [41])! != result || (int)get.Method.Invoke(visitor, [41])! != result
        || subtract(result) != 41)
        throw new Exception("Generic delegate or reflection target changed.");
    checksum = unchecked(checksum * 31 + value + result);
}
Console.WriteLine(receivers.Count);
Console.WriteLine(checksum);

static void Add<T>(List<Visitor> result)
{
    result.Add(new Reader<T>(result.Count + 1));
    result.Add(new Reader<T[]>(result.Count + 1));
    result.Add(new Reader<Cell<T>>(result.Count + 1));
    result.Add(new Reader<Cell<T>[]>(result.Count + 1));
}

[MethodImpl(MethodImplOptions.NoInlining)]
static int Visit<T>(Visitor visitor) =>
    visitor.Read<T>(1) + visitor.Read<T[]>(2) + visitor.Read<Cell<T>>(3) + visitor.Read<Cell<T>[]>(4);

sealed class Cell<T>;

abstract class Visitor
{
    public abstract int Read<T>(int value);
    public abstract int Subtract<T>(int value);
}

sealed class Reader<TOwner>(int seed) : Visitor
{
    public override int Read<T>(int value) => value + seed;
    public override int Subtract<T>(int value) => value - seed;
}
