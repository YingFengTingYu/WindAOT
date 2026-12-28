using System.Runtime.CompilerServices;

static class Program
{
    readonly struct Entry(int key, object value)
    {
        public readonly int Key = key;
        public readonly object Value = value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Transfer<T>(Span<T> source, Span<T> destination, int operation)
    {
        ReadOnlySpan<T> readOnly = source;
        switch (operation)
        {
            case 0: source.CopyTo(destination); return true;
            case 1: return source.TryCopyTo(destination);
            case 2: readOnly.CopyTo(destination); return true;
            case 3: return readOnly.TryCopyTo(destination);
            default: throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }

    static void Check(bool valid)
    {
        if (!valid) throw new InvalidOperationException("Unexpected span copy");
    }

    static void Verify<T>(T a, T b, T c, T d, Func<T, T, bool> same)
    {
        for (int op = 0; op < 4; ++op)
        {
            T[] src = { a, b, c, d };
            T[] dst = { d, c, b, a };
            Check(Transfer(Span<T>.Empty, Span<T>.Empty, op));
            Check(Transfer(Span<T>.Empty, dst.AsSpan(1, 2), op));
            try
            {
                bool copied = Transfer(src.AsSpan(), dst.AsSpan(1, 3), op);
                Check((op == 1 || op == 3) && !copied);
            }
            catch (ArgumentException e) when (e.ParamName == "destination")
            {
                Check(op == 0 || op == 2);
            }
            Check(same(dst[0], d) && same(dst[1], c) && same(dst[2], b) && same(dst[3], a));
            Check(Transfer(src.AsSpan(), dst.AsSpan(), op));
            Check(same(dst[0], a) && same(dst[1], b) && same(dst[2], c) && same(dst[3], d));
            Check(Transfer(src.AsSpan(1, 2), dst.AsSpan(), op));
            Check(same(dst[0], b) && same(dst[1], c) && same(dst[2], c) && same(dst[3], d));

            Check(Transfer(src.AsSpan(0, 3), src.AsSpan(1), op));
            GC.Collect();
            Check(same(src[0], a) && same(src[1], a) && same(src[2], b) && same(src[3], c));
            Check(Transfer(src.AsSpan(1), src.AsSpan(0, 3), op));
            GC.Collect();
            Check(same(src[0], a) && same(src[1], b) && same(src[2], c) && same(src[3], c));
        }
    }

    static void Main()
    {
        Verify(23, 45, 67, 89, static (x, y) => x == y);
        Console.WriteLine("Integer copies passed");
        Verify(new object(), new object(), new object(), new object(), static (x, y) => ReferenceEquals(x, y));
        Console.WriteLine("Reference copies passed");
        Verify(new Entry(1, new object()), new Entry(2, new object()), new Entry(3, new object()), new Entry(4, new object()),
            static (x, y) => x.Key == y.Key && ReferenceEquals(x.Value, y.Value));
        Console.WriteLine("Struct copies with references passed");
    }
}
