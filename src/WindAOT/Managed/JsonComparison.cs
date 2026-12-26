using System.Text.Json;

namespace WindAOT.Managed;

internal readonly partial struct TreeElement
{
    public static bool DeepEquals(TreeElement left, TreeElement right)
    {
        if (left.Node == null || right.Node == null) throw new InvalidOperationException();
        CheckDocument(left.Node);
        CheckDocument(right.Node);
        return EqualValues(left.Node, right.Node);
    }

    private static void CheckDocument(JsonTree node)
    {
        while (node.Parent != null) node = node.Parent;
        if (node.DocumentDisposed) throw new ObjectDisposedException(nameof(JsonDocument));
    }

    private static bool EqualValues(JsonTree a, JsonTree b)
    {
        if (a.Kind != b.Kind) return false;
        if (a.Kind == JsonValueKind.String) return a.Text == b.Text;
        if (a.Kind == JsonValueKind.Number) return EqualNumbers(a.Text!, b.Text!);
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            var left = a.At(i);
            var right = b.At(i);
            if (a.Kind == JsonValueKind.Object && left.Name != right.Name)
                return EqualUnorderedProperties(a, b, i);
            if (!EqualValues(left, right)) return false;
        }
        return true;
    }

    private static bool EqualUnorderedProperties(JsonTree a, JsonTree b, int start)
    {
        // Only the unpaired suffix needs an index. Link occurrences of each
        // name in encounter order. Zero is the end marker for one-based slots.
        var head = new Dictionary<string, int>();
        var next = new int[b.Count - start];
        for (int i = b.Count - 1; i >= start; --i)
        {
            string key = b.At(i).Name!;
            if (head.TryGetValue(key, out int slot)) next[i - start] = slot;
            head[key] = i + 1;
        }
        for (int i = start; i < a.Count; ++i)
        {
            var child = a.At(i);
            string key = child.Name!;
            if (!head.TryGetValue(key, out int slot) || slot == 0) return false;
            if (!EqualValues(child, b.At(slot - 1))) return false;
            head[key] = next[slot - 1 - start];
        }
        return true;
    }

    // Input tokens have already passed the JSON number grammar. Track the
    // significant digits in place and the power of ten at the final digit.
    // Parsing as double would lose integer precision and underflow tiny values.
    private static int SignificantDigits(string token, out int first, out int last)
    {
        first = last = -1;
        int i = token[0] == '-' ? 1 : 0;
        int digits = 0, point = -1, end = 0;
        for (; i < token.Length; i++)
        {
            char c = token[i];
            if (c is 'e' or 'E') break;
            if (c == '.') { point = digits; continue; }
            ++digits;
            if (c == '0') continue;
            if (first < 0) first = i;
            last = i;
            end = digits;
        }
        if (point < 0) point = digits;
        long exponent = 0;
        if (i < token.Length)
        {
            ++i;
            bool minus = token[i] == '-';
            if (minus || token[i] == '+') ++i;
            long limit = minus ? 2147483648L : int.MaxValue;
            for (; i < token.Length; i++)
            {
                exponent = exponent * 10 + (token[i] - '0');
                if (exponent > limit) throw new ArgumentOutOfRangeException("exponent");
            }
            if (minus) exponent = -exponent;
        }
        return unchecked((int)exponent + point - end);
    }

    private static bool EqualNumbers(string a, string b)
    {
        int powerA = SignificantDigits(a, out int i, out int lastA);
        int powerB = SignificantDigits(b, out int j, out int lastB);
        if (i < 0 || j < 0) return i == j;
        if (powerA != powerB || (a[0] == '-') != (b[0] == '-')) return false;
        while (i <= lastA && j <= lastB)
        {
            if (a[i] == '.') i++;
            if (b[j] == '.') j++;
            if (a[i++] != b[j++]) return false;
        }
        return i > lastA && j > lastB;
    }
}
