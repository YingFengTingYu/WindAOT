using System.Runtime.CompilerServices;
using System.Reflection;

sealed class Names
{
    public static int 数量;
    public static int 总数;
    public static string 状态 = "";
    public static int __;
    public int 高;
    public int 宽;
    public long _;
}

sealed class Pair<T, U> { }
sealed class Left { }
sealed class Right { }
static class Store<T> { public static int Value; }
readonly struct Cursor<T>(List<T> items)
{
    public readonly List<T>.Enumerator Inner = items.GetEnumerator();
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Write<T>(int value) => Store<T>.Value = value;
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Read<T>() => Store<T>.Value;

    // Use a few method instantiations to produce a long nested TypeSpec.
    static void Root<T>(int n) => Level1<Pair<T, T>>(n);
    static void Level1<T>(int n) => Level2<Pair<T, T>>(n);
    static void Level2<T>(int n) => Level3<Pair<T, T>>(n);
    static void Level3<T>(int n) => Level4<Pair<T, T>>(n);
    static void Level4<T>(int n) => Level5<Pair<T, T>>(n);
    static void Level5<T>(int n) => Last<Pair<T, T>>(n);

    static void Last<T>(int n)
    {
        if (Read<T>() != n - 2 && n > 2) throw new Exception("shared static");
        Write<T>(n);
        if (Read<T>() != n) throw new Exception("lost value");
        var type = typeof(T);
        for (int i = 0; i < 6; i++)
        {
            var pair = type.GetGenericArguments();
            if (pair.Length != 2 || pair[0] != pair[1]) throw new Exception("type tree");
            type = pair[0];
        }
        if (type != (n % 2 == 1 ? typeof(Left) : typeof(Right))) throw new Exception("leaf");
    }

    static void Main()
    {
        Names.数量 = 31;
        Names.总数 = 32;
        Names.状态 = "ok";
        Names.__ = 33;
        var size = new Names { 高 = 7, 宽 = 11, _ = 13 };
        if (Names.数量 != 31 || Names.总数 != 32 || Names.状态 != "ok" || Names.__ != 33
            || size.高 != 7 || size.宽 != 11 || size._ != 13) throw new Exception("field alias");
        if ((int)typeof(Names).GetField("总数")!.GetValue(null)! != 32
            || (int)typeof(Names).GetField("宽")!.GetValue(size)! != 11) throw new Exception("field metadata");
        CheckNested(new List<Left> { new() });
        CheckNested(new List<Right> { new() });
        Root<Left>(1);
        Root<Right>(2);
        Root<Left>(3);
        Root<Right>(4);
        Console.WriteLine("Generated identifiers passed");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckNested<T>(List<T> items)
    {
        object a = new Cursor<T>(items);
        object b = new Cursor<T>(items);
        object other = new Cursor<T>(new List<T>(items));
        if (!a.Equals(b) || a.Equals(other) || a.GetHashCode() != b.GetHashCode())
            throw new Exception("nested generic field comparison");
    }
}
