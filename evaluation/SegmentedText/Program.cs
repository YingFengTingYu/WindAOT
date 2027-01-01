using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

// Check content, Capacity, and slices against the same operations on CoreCLR.
// Deliberately vary the amount of space left before each expanding append.
static class Program
{
    private static long digest;
    private static int cases;

    private static StringBuilder Create(int seed)
    {
        var sb = new StringBuilder(1 + seed % 23);
        for (int j = 0; j < 112; j++)
        {
            sb.Append((char)('a' + j % 23), 401 + (j * 97 + seed) % 911);
            sb.Append("界\0-\ud83c\udf31/").Append(j).Append(-j);
        }
        return sb;
    }

    private static void Record(StringBuilder sb)
    {
        string text = sb.ToString();
        if (text.Length != sb.Length || !sb.Equals(text.AsSpan())) throw new Exception("Span mismatch");
        var check = new StringBuilder(text);
        if (!check.Equals(sb) || !sb.Equals(check)) throw new Exception("Flat mismatch");
        int n = 0;
        foreach (var chunk in sb.GetChunks())
        {
            foreach (char c in chunk.Span)
            {
                if (c != text[n]) throw new Exception("Chunk mismatch");
                n++;
            }
        }
        if (n != sb.Length) throw new Exception("Missing characters");
        digest = unchecked((digest * 37 + n) * 37 + sb.Capacity);
        for (int i = 0; i < text.Length; ++i)
        {
            if (sb[i] != text[i]) throw new Exception("Index mismatch");
            digest = unchecked(digest * 31 + text[i]);
        }
        cases++;
    }

    private static void Exercise(int seed)
    {
        var sb = Create(seed);
        GC.Collect();
        Record(sb);
        string text = sb.ToString();
        char[] arr = new char[text.Length + 14];
        for (int i = 0; i < 32; i++)
        {
            int first = 1739 * i;
            int count = (text.Length - first) * (32 - i) / 32;
            sb.CopyTo(first, arr, 7, count);
            if (!arr.AsSpan(7, count).SequenceEqual(text.AsSpan(first, count)))
                throw new Exception("Array copy mismatch");
            sb.CopyTo(first, arr.AsSpan(1), count);
            if (!arr.AsSpan(1, count).SequenceEqual(text.AsSpan(first, count)))
                throw new Exception("Span copy mismatch");
        }
        var other = Create(seed);
        if (!other.Equals(sb)) throw new Exception("Builder mismatch");
        foreach (int i in new[] {0, 15, 7999, 8000, 17920, sb.Length - 1})
        {
            sb[i] = 'Ω';
            if (other.Equals(sb) || sb.Equals(text.AsSpan())) throw new Exception("Changed character missed");
            sb[i] = text[i];
        }

        var split = new StringBuilder(16111).Append(text, 0, 13579);
        split.Append(sb, 13579, text.Length - 13579);
        if (!split.Equals(sb) || !sb.Equals(split)) throw new Exception("Unequal page sizes");
        Record(split);
        sb.Append(sb, 777, sb.Length - 777).Append(other);
        Record(sb);
        sb.Insert(8123, "new", 2).Remove(14063, 21117);
        Record(sb);
        other.Replace('v', 'a', 65, other.Length - 77).Replace("界\0-", "12345");
        Record(other);
        split.Length = 5555;
        split.Length = 75001;
        Record(split);
        split.Length--;
        split.Length++;
        Record(split);
        split.Clear().Append("again");
        Record(split);
    }

    private static void Unmaterialized()
    {
        var sb = Create(3);
        string expected = sb.ToString();
        sb.Append(sb, 4091, 40555);
        var other = Create(12);
        sb.Append(other, 19091, 17211);
        expected += expected.Substring(4091, 40555) + other.ToString().Substring(19091, 17211);
        GC.Collect();
        var copy = new char[sb.Length];
        sb.CopyTo(0, copy, 0, sb.Length);
        if (new string(copy) != expected || sb.ToString() != expected) throw new Exception("Unflattened copies");
        Record(sb);

        Record(Create(71).Remove(7000, 25000));
        Record(Create(82).Insert(5120, "!"));
        Record(Create(11).Clear().Append("clear"));
        Record(Create(13).Replace('c', '\0', 9000, 7228));
        Record(Create(7).Replace('c', 'd'));
        sb = Create(9);
        sb.Length = 3456;
        Record(sb);
        sb = Create(6);
        sb.Length += 32000;
        Record(sb);
        sb = Create(0);
        sb[sb.Length - 1] = 'Q';
        Record(sb);

        var a = new StringBuilder(8000).Append('a', 8000).Append('b', 8000).Append('c', 8000);
        var method = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var b = (StringBuilder)method.Invoke(a, null)!;
        a.Append('!');
        a[0] = 'X';
        if (b[0] != 'X') throw new Exception("Growth detached an earlier chunk");
        Record(a);
        Record(b);
        var borrowed = new StringBuilder(8000).Append('a', 8000).Append('b', 8000).Append('c', 7999);
        borrowed.Append($"{new WriteBack(borrowed)}");
        if (borrowed[23999] != 'Z') throw new Exception("Lost formatter writes");
        Record(borrowed);
    }

    private sealed class WriteBack(StringBuilder sb) : ISpanFormattable
    {
        public bool TryFormat(Span<char> destination, out int written, ReadOnlySpan<char> format, IFormatProvider? provider)
        {
            if (destination.Length != 1) throw new Exception("Wrong available capacity");
            sb.Append("xy");
            GC.Collect();
            destination[0] = 'Z';
            written = 0;
            return true;
        }

        public string ToString(string? format, IFormatProvider? provider) => throw new Exception("Unexpected fallback");
    }

    private static void Readers()
    {
        var clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;
        for (int pass = 0; pass < 12; ++pass)
        {
            var text = Create(pass);
            string expected = text.ToString();
            using var start = new ManualResetEventSlim();
            var threads = new Thread[4];
            for (int i = 0; i < threads.Length; ++i)
            {
                int reader = i;
                threads[i] = new Thread(() =>
                {
                    start.Wait();
                    for (int j = 0; j < 8; j++)
                    {
                        if (reader == 0)
                        {
                            var snapshot = (StringBuilder)clone.Invoke(text, null)!;
                            if (snapshot.ToString() != expected || snapshot.Append('!').ToString() != expected + "!")
                                throw new Exception("Concurrent clone");
                        }
                        else if (reader == 1)
                        {
                            if (text[j] != expected[j] || text[text.Length - 1] != expected[^1])
                                throw new Exception("Concurrent index");
                        }
                        else if (reader == 2)
                        {
                            var chars = new char[text.Length];
                            text.CopyTo(0, chars, 0, chars.Length);
                            if (new string(chars) != expected) throw new Exception("Concurrent copy");
                        }
                        else if (text.ToString() != expected) throw new Exception("Concurrent ToString");
                    }
                });
                threads[i].Start();
            }
            start.Set();
            foreach (var thread in threads) thread.Join();
            Record(text);
        }
    }

    private static void Boundaries()
    {
        var empty = (StringBuilder)RuntimeHelpers.GetUninitializedObject(typeof(StringBuilder));
        if (empty.Append('x', 0).Length != 0) throw new Exception("Empty append");
        var sb = new StringBuilder(8192, 20000).Append('x', 8192);
        sb.Append('y', 11808);
        try
        {
            sb.Append('!');
            throw new Exception("MaxCapacity");
        }
        catch (ArgumentOutOfRangeException) { }
        Record(sb);
        sb = Create(7);
        sb.Capacity = sb.Length;
        Record(sb);
        sb.Append(new string('~', 32768));
        Record(sb);
        sb.EnsureCapacity(250000);
        Record(sb);
        sb = Create(9);
        sb.Replace("界\0-", "q");
        Record(sb);

        var source = Create(19);
        var clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var copy = (StringBuilder)clone.Invoke(source, null)!;
        source[0] = '1';
        copy[copy.Length - 1] = '2';
        if (copy[0] != '1' || source[source.Length - 1] != '2') throw new Exception("Shallow copy");
        Record(copy);
        Record(source);
        var target = Create(1);
        target.Append($"{new Reenter(target)}");
        Record(target);
    }

    private sealed class Reenter(StringBuilder sb) : ISpanFormattable
    {
        public bool TryFormat(Span<char> destination, out int written, ReadOnlySpan<char> format, IFormatProvider? provider)
        {
            foreach (char c in destination)
                if (c != 0) throw new Exception("Tail not initialized");
            sb.Append('Z', 18000);
            GC.Collect();
            if (!destination.IsEmpty && destination[0] != 'Z') throw new Exception("Missing old span");
            written = 0;
            return true;
        }

        public string ToString(string? format, IFormatProvider? provider) => throw new Exception("Unexpected fallback");
    }

#if MARSHAL_TEXT
    [DllImport("kernel32.dll", EntryPoint = "lstrlenW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int NativeLength([In] StringBuilder text);

    [DllImport("kernel32.dll", EntryPoint = "lstrcpynW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CopyWide([Out] StringBuilder target, string value, int capacity);

    [DllImport("kernel32.dll", EntryPoint = "lstrcpynA", ExactSpelling = true, CharSet = CharSet.Ansi)]
    private static extern IntPtr CopyNarrow([In, Out] StringBuilder target, string value, int capacity);

    private static void CopyBack(string value, bool wide)
    {
        // CoreCLR can keep only the final chunk on copy back. NativeAOT
        // can keep the full capacity. Compare identical chunk histories
        // on the same runtime, with and without a prior indexed write.
        int Copy(bool edit)
        {
            var target = new StringBuilder(8000).Append('x', 8000).Append('y');
            if (edit) target[0] = 'x';
            int capacity = target.Capacity;
            var result = wide ? CopyWide(target, value, capacity) : CopyNarrow(target, value, capacity);
            if (result == IntPtr.Zero || target.ToString() != value)
                throw new Exception("Native copy back");
            int observed = target.Capacity;
            if (target.Append('!').ToString() != value + "!" || target.Capacity != observed)
                throw new Exception("Append after native write");
            target.EnsureCapacity(capacity);
            if (target.Capacity != capacity) throw new Exception("Restoring capacity");
            Record(target);
            return observed;
        }
        if (Copy(false) != Copy(true)) throw new Exception("Capacity changed with storage layout");
    }
#endif

    public static void Main()
    {
        foreach (int seed in new[] { 0, 5, 11, 79, 213 }) Exercise(seed);
        Boundaries();
        Unmaterialized();
        Readers();
#if MARSHAL_TEXT
        var text = new StringBuilder();
        for (int i = 0; i < 40; ++i) text.Append('t', 1347);
        if (NativeLength(text) != text.Length) throw new Exception("Unicode marshalling");
        Record(text);
        CopyBack("", true);
        CopyBack("", false);
        CopyBack("北京🌱", true);
        CopyBack("text", false);
#endif
        Console.WriteLine($"{cases} {digest}");
    }
}
