using System.Reflection;
using System.Text;

// Check a custom formatter observing spare characters without consuming
// them. In particular, shortening a builder does not create fresh storage.
static void Probe(StringBuilder sb, string start, bool reenter = false)
{
    var probe = new TailProbe(start, reenter ? sb : null);
#if COMPOSITE_STRING
    sb.AppendFormat("{0}", probe);
#else
    sb.Append($"{probe}");
#endif
    if (probe.Calls != 1) throw new Exception("TryFormat not called");
}

var sb = new StringBuilder(32);
Probe(sb, new string('\0', 32));
sb.Append("abcdef");
sb.Length = 3;
Probe(sb, "def\0");
sb.Length = 6;
if (sb.ToString() != "abc\0\0\0") throw new Exception("Did not zero Length extension");
sb.Clear().Append("ABCDEFG");
sb.Remove(1, 3);
Probe(sb, "EFG\0");
sb.Capacity = 63;
Probe(sb, new string('\0', sb.Capacity - sb.Length));
sb.Clear().Append("012345");
sb.Clear();
Probe(sb, "012345");
sb.Append("go");
Probe(sb, "2345", true);
if (sb.ToString() != "go" + new string('x', 257)) throw new Exception("Reentrant growth");

// Reflection is an unusual way to acquire a second owner for one buffer.
// The two lengths change independently even while both refer to the same data.
var left = new StringBuilder(32);
var clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;
var right = (StringBuilder)clone.Invoke(left, null)!;
left.Append("abc");
Probe(right, "abc\0");
if (left.ToString() != "abc") throw new Exception("Clobbered original");
right.Append("ABCDEF");
Probe(left, "DEF\0");
if (right.ToString() != "ABCDEF" || left.ToString() != "ABC") throw new Exception("Shallow clone");
var source = new StringBuilder(4096).Append("shared");
var copies = new StringBuilder[4];
var workers = new Thread[copies.Length];
for (int i = 0; i < workers.Length; ++i)
{
    int index = i;
    workers[i] = new Thread(() => copies[index] = (StringBuilder)clone.Invoke(source, null)!);
    workers[i].Start();
}
foreach (Thread worker in workers) worker.Join();
source.Append("tail");
foreach (var copy in copies)
{
    if (copy.ToString() != "shared") throw new Exception("Changed clone length");
    Probe(copy, "tail\0");
}
if (source.ToString() != "sharedtail") throw new Exception("Clobbered source");
Console.WriteLine("Builder tails passed");

sealed class TailProbe(string expected, StringBuilder? reenter) : ISpanFormattable
{
    public int Calls;

    public bool TryFormat(Span<char> destination, out int written, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        Calls++;
        if (!destination.StartsWith(expected.AsSpan())) throw new Exception("Wrong remaining characters");
        if (reenter != null)
        {
            reenter.Append('x', 257);
            if (destination[0] != 'x') throw new Exception("Old chunk was not filled");
        }
        written = 0;
        return true;
    }

    public string ToString(string? format, IFormatProvider? provider) => throw new Exception("Unexpected fallback");
}
