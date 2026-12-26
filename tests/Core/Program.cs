using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Probes;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
struct Record
{
    public byte Code;
    public int Score;
    public short Delta;
}

[StructLayout(LayoutKind.Explicit, Size = 4)]
struct Overlay
{
    [FieldOffset(0)] public uint Word;
    [FieldOffset(0)] public byte First;
}

struct Vec
{
    public int X;
    public int Y;
    public Vec(int x, int y) { X = x; Y = y; }
    public readonly int Dot(Vec other) => X * other.X + Y * other.Y;
    public void Advance(int x) { X += x; Y -= x; }
}

sealed class Chain<T>
{
    public T Value;
    public Chain<T>? Prior;
    public static int Count = 100;
    public T PreviousValue() => Prior!.Value;

    public Chain(T value, Chain<T>? prior)
    {
        Value = value;
        Prior = prior;
        Count++;
    }
}

static class Deferred<T>
{
    public static int Number = 40;
    public static ref int Address() => ref Number;
}

struct Strict
{
    static Strict() { Deferred<int>.Number++; }
    public readonly int Read() => Deferred<int>.Number;
}

struct Cell<T> { public T Item; }

struct Amount
{
    public int Raw;
    public static int SlowCalls;
    public Amount(int n) => Raw = n;
    private void Increment() => Raw++;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Slow(int n)
    {
        ++SlowCalls;
        if (n < 0) throw new InvalidOperationException();
        return n * 7;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Amount Add(Amount value, Cell<int> delta)
    {
        // Only the argument copy may change. On a slow edge the original
        // method must receive its original input and perform each effect once.
        value.Increment();
        if (delta.Item == 0) return new Amount(Slow(value.Raw));
        return new Amount(value.Raw + delta.Item);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref readonly int Address(in Amount a) => ref a.Raw;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Read(Amount value, bool indirect) =>
        indirect ? Address(in value) : value.Raw + 2;

    public static implicit operator Amount(int raw) => new(raw);

    public static Amount operator +(Amount left, Amount right)
    {
        left.Increment();
        return right.Raw == 0 ? new Amount(Slow(left.Raw)) : new Amount(left.Raw + right.Raw);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Amount operator -(Amount value) => new(-value.Raw);
}

static class Program
{
    static int counter;
    static readonly int[] table = [0x01020304, -2, 731, 2147483647, -217];
    static readonly ushort[] years = [2001, 2002, 2003, 2004];
    static readonly long[] wide = [-1, 0x1234567890abcdef, long.MaxValue, long.MinValue];

    static void Swap<T>(ref T left, ref T right) => (left, right) = (right, left);

    static int Choose(int x) => x switch
    {
        0 => -2,
        1 => 3,
        2 => -5,
        3 => 7,
        4 => -11,
        5 => 13,
        _ => 19
    };

    static int Fibonacci(int n) => n <= 1 ? n : Fibonacci(n - 1) + Fibonacci(n - 2);

    static int Word32() => 4;
    static int Word64() => 8;

    static void Data()
    {
        Console.WriteLine("汉字 / 🌱");
        string a = "你好🌊", b = " · world";
        var combined = string.Concat(a, b);
        Console.WriteLine(combined.Length);
        Console.WriteLine(combined.Substring(1, 3));
        Console.WriteLine(combined[0]);
        Console.WriteLine(combined == "你好🌊 · world");
        Console.WriteLine(table[0]);
        Console.WriteLine(years[2]);
        Console.WriteLine(wide[1]);
        Console.WriteLine(0x01020304u == new Overlay { Word = 0x01020304u }.Word);
        Console.WriteLine((new Overlay { Word = 0x01020304u }).First == (BitConverter.IsLittleEndian ? 4 : 1));
        var records = new Record[2];
        records[1].Code = 7;
        records[1].Score = -3000;
        records[1].Delta = -2;
        Console.WriteLine(records[1].Score + records[1].Delta + records[1].Code);
        var vectors = new Vec[2];
        vectors[0] = new Vec(2, 3);
        vectors[1] = new Vec(7, -1);
        Swap(ref vectors[0], ref vectors[1]);
        vectors[0].Advance(3);
        Console.WriteLine(vectors[0].Dot(vectors[1]));
        int x = 1, y = 2;
        Swap(ref x, ref y);
        Console.WriteLine(x * 10 + y);
    }

    static void Heap()
    {
        Chain<Vec>? chain = null;
        for (int i = 0; i < 160; i++) chain = new Chain<Vec>(new Vec(i, i + 1), chain);
        var text = new Chain<string>("still live", null);
        GC.Collect();
        int sum = 0;
        while (chain != null)
        {
            sum += chain.Value.X;
            chain = chain.Prior;
        }
        Console.WriteLine(sum);
        Console.WriteLine(text.Value);
        Console.WriteLine(Chain<Vec>.Count);
        Console.WriteLine(Chain<string>.Count);
        object boxed = new Vec(12, 1);
        Console.WriteLine(boxed is Vec);
        Console.WriteLine(((Vec)boxed).X);
        Console.WriteLine(ArgumentSnapshot(new Chain<int>(0, null)));
    }

    static int Replace(ref Chain<int> slot, int number)
    {
        slot = new Chain<int>(number, null);
        GC.Collect();
        return number;
    }

    static int Pair(Chain<int> earlier, int later) => earlier.Value * 100 + later;

    static int ArgumentSnapshot(Chain<int> value)
    {
        // Construct through ref so no other caller temporary owns the first node.
        // The second argument overwrites the slot while the old copy is live.
        Replace(ref value, 42);
        return Pair(value, Replace(ref value, 17));
    }

    static int ReadX(ref Vec v) => v.X;
    // Keep the same probe buildable on .NET Framework and .NET Standard.
    static unsafe ref Vec NullVector() => ref *(Vec*)0;

    static int LeafChecks(Chain<int> item)
    {
        var v = new Vec(7, -6);
        int score = v.Dot(v) + ReadX(ref v);
        // The same body is reachable through a possibly null managed pointer.
        try { score += NullVector().Dot(v); }
        catch (NullReferenceException) { score += 100; }
        try { score += ReadX(ref NullVector()); }
        catch (NullReferenceException) { score += 400; }
        // Testing the receiver of a call doesn't prove its fields non-null.
        try { score += item.PreviousValue(); }
        catch (NullReferenceException) { score += 200; }
        return score;
    }

    static int Checked(int x, int y)
    {
        try
        {
            if (x == -1) throw new InvalidOperationException("handled");
            if (x == -2) return table[y];
            if (x == -3) return checked(x * y);
            return checked(x + 17) / y;
        }
        catch (IndexOutOfRangeException) { return 31; }
        catch (DivideByZeroException) { return 32; }
        catch (OverflowException) { return 33; }
        catch (InvalidOperationException e) { Console.WriteLine(e.Message); return 34; }
        finally { counter += 7; }
    }

    static void Nested()
    {
        try
        {
            try { throw new ArgumentNullException(); }
            catch (ArgumentException) { counter += 2; throw; }
            finally { counter *= 2; }
        }
        catch (Exception) { Console.WriteLine(counter); }
    }

    static long Rotate(long x, int offset) => (x >> offset) ^ (x << offset);

    static unsafe int Main(string[] args)
    {
        // Explicit value type initialization must run before an instance call.
        // The first static access of another specialization takes its address.
        Console.WriteLine(default(Strict).Read());
        Console.WriteLine(default(Strict).Read());
        Console.WriteLine(++Deferred<byte>.Address());
        Console.WriteLine(Deferred<int>.Number);
        Console.WriteLine(LeafChecks(new Chain<int>(0, null)));
        var amount = new Amount(44);
        Console.WriteLine(Amount.Add(amount, new Cell<int> { Item = 19 }).Raw);
        Console.WriteLine(Amount.Add(amount, default).Raw);
        try { Console.WriteLine(Amount.Add(new Amount(-10), default).Raw); }
        catch (InvalidOperationException) { Console.WriteLine(Amount.SlowCalls); }
        Console.WriteLine(Amount.Read(amount, false));
        Console.WriteLine(Amount.Read(amount, true));
        Console.WriteLine((amount + 3).Raw);
        Console.WriteLine((amount + 0).Raw);
        try { Console.WriteLine((-amount + 0).Raw); }
        catch (InvalidOperationException) { Console.WriteLine(Amount.SlowCalls); }
        Console.WriteLine(amount.Raw);
        Console.WriteLine((IntPtr.Size == 8 ? Word64() : Word32()) == UIntPtr.Size);
        Console.WriteLine((UIntPtr.Size != 4 ? Word64() : Word32()) == IntPtr.Size);
        Console.WriteLine(sizeof(Record));
        Console.WriteLine(args.Length);
        if (args.Length != 0) Console.WriteLine(args[0]);
        Data();
        Heap();
        Console.WriteLine(Checked(1, 2));
        Console.WriteLine(Checked(-2, -1));
        Console.WriteLine(Checked(1, 0));
        Console.WriteLine(Checked(int.MaxValue, 1));
        Console.WriteLine(Checked(-3, int.MinValue));
        Console.WriteLine(Checked(-1, 0));
        Nested();
        int score = 0;
        for (int i = -1; i <= 7; ++i) score += Choose(i);
        Console.WriteLine(score);
        Console.WriteLine(Fibonacci(12));
        Console.WriteLine(Rotate(-1234567891234567L, 67));
        Console.WriteLine(Rotate(-1234567891234567L, 0));
        return 0;
    }
}
