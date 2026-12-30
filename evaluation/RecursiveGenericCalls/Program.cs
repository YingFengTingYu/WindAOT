using System.Runtime.CompilerServices;

struct Layer<T> { }
sealed class Wrap<T> { }
interface IWalk { int Walk<T>(int n); }
sealed class WalkImpl : IWalk
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    int IWalk.Walk<T>(int n) => n > 0 ? 1 + ((IWalk)this).Walk<Layer<T>>(n - 1) : 0;
}

class Visitor
{
    public virtual int Visit<T>(int n) => 0;
}

sealed class Recurse : Visitor
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override int Visit<T>(int n) => n > 0 ? 1 + Next<T>(this, n - 1) : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Next<T>(Visitor visitor, int n) => visitor.Visit<Layer<T>>(n);
}

sealed class Construct<T>
{
    public readonly int Count;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Construct(int n) => Count = n > 0 ? 1 + new Construct<Layer<T>>(n - 1).Count : 0;
}

abstract class Factory
{
    public abstract Factory Next();
    public abstract int Level { get; }
}
class Factory<T>(int level) : Factory
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Factory Next() => new DerivedFactory<T>(Level + 1);
    public override int Level => level;
}
class MidFactory<T>(int level) : Factory<T>(level);
sealed class DerivedFactory<T>(int level) : MidFactory<Layer<T>>(level);

static class Owner<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Step(int n) => n > 0 ? 1 + Owner<Layer<T>>.Step(n - 1) : 0;
}

static class Program
{
    static int visits;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Values<T>(int n) where T : new()
    {
        visits++;
        if (n > 0) Values<Layer<T>>(n - 1);
        return new T()!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object References<T>(int n) where T : new()
    {
        visits++;
        if (n > 0) References<Wrap<T>>(n - 1);
        return new T()!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Arrays<T>(int n) => n > 0 ? 1 + Arrays<T[]>(n - 1) : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Odd<T>(int n) => n > 0 ? 1 + Even<Layer<T>>(n - 1) : 0;
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Even<T>(int n) => n > 0 ? 1 + Odd<T>(n - 1) : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Stable<T>(int n) => n > 0 ? 1 + Stable<T>(n - 1) : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Rotate<T, U>(int n) => n > 0 ? 1 + Rotate<U, T>(n - 1) : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Fixed<T>(int n) => n > 0 ? 1 + Fixed<Layer<Layer<Layer<Layer<Layer<Layer<int>>>>>>>(n - 1) : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int GrowFirst<T, U>(int n) => n > 0 ? 1 + GrowFirst<Layer<U>, int>(n - 1) : 0;

    static int Advance(int n)
    {
        Factory current = new Factory<int>(0);
        while (n-- > 0) current = current.Next();
        return current.Level;
    }

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static void Inspect(string name, Action<int> call)
    {
        for (int depth = 0; depth <= 12; depth++)
        {
            visits = 0;
            try { call(depth); }
            catch (TypeLoadException)
            {
                Console.WriteLine(name + " rejected at " + depth + " after " + visits);
                return;
            }
        }
        Console.WriteLine(name + " allowed through 12");
    }

    static void ExpectLimit(string name, Action<int> call, int boundary, bool countVisits = false)
    {
        void ExpectTypeLoad(int n)
        {
            visits = 0;
            try { call(n); throw new Exception("missing TypeLoadException for " + name); }
            catch (TypeLoadException) { }
            if (countVisits && visits != boundary) throw new Exception("wrong import boundary for " + name);
        }
        call(boundary - 1);
        if (RuntimeFeature.IsDynamicCodeSupported)
            call(boundary);
        else
        {
            ExpectTypeLoad(boundary);
            ExpectTypeLoad(100);
        }
        Console.WriteLine("PASS " + name);
    }

    static int Main(string[] args)
    {
        IWalk walk = new WalkImpl();
        Visitor visitor = new Recurse();
        if (args.Length != 0)
        {
            Inspect("value", n => Values<int>(n));
            Inspect("class", n => References<int>(n));
            Inspect("array", n => Arrays<object>(n));
            Inspect("owner", n => Owner<int>.Step(n));
            Inspect("mutual", n => Odd<int>(n));
            Inspect("interface", n => walk.Walk<int>(n));
            Inspect("virtual", n => visitor.Visit<int>(n));
            Inspect("constructor", n => new Construct<int>(n));
            Inspect("inherited", n => Advance(n));
            return 100;
        }
        Check(Values<int>(2) is int && visits == 3, "shallow value recursion");
        visits = 0;
        Check(References<int>(2) is int && visits == 3, "shallow reference recursion");
        Check(Arrays<object>(2) == 2, "shallow array recursion");
        Check(Owner<int>.Step(2) == 2 && Odd<int>(4) == 4, "owner and mutual recursion");
        Check(walk.Walk<int>(2) == 2 && visitor.Visit<int>(2) == 2, "interface and virtual recursion");
        Check(new Construct<int>(2).Count == 2, "constructor recursion");
        Check(Advance(2) == 2, "inherited dispatch");
        ExpectLimit("value cycle", n => Values<int>(n), 4, countVisits: true);
        ExpectLimit("class cycle", n => References<int>(n), 5, countVisits: true);
        ExpectLimit("array cycle", n => Arrays<object>(n), 5);
        ExpectLimit("owner cycle", n => Owner<int>.Step(n), 4);
        ExpectLimit("mutual cycle", n => Odd<int>(n), 8);
        ExpectLimit("interface cycle", n => walk.Walk<int>(n), 4);
        ExpectLimit("virtual cycle", n => visitor.Visit<int>(n), 5);
        ExpectLimit("constructor cycle", n => new Construct<int>(n), 4);
        ExpectLimit("inherited cycle", n => Advance(n), 5);
        Check(Stable<Layer<Layer<Layer<Layer<Layer<int>>>>>>(100) == 100, "stable deep argument");
        Check(Rotate<int, Layer<int>>(100) == 100, "parameter permutation");
        Check(Fixed<int>(100) == 100, "fixed closed substitution");
        Check(GrowFirst<string, Layer<int>>(100) == 100, "growth outside cycle");
        return 100;
    }
}
