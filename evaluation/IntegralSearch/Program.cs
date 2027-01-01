using System.Runtime.CompilerServices;

Check((byte)0xff);
Check((sbyte)-1);
Check((ushort)0x8000);
Check((short)-123);
Check('\udfff');
Check(int.MinValue);
Check(uint.MaxValue);
Check(long.MinValue);
Check(ulong.MaxValue);
for (int i = 0; i <= 65; ++i)
{
    var text = "!" + new string('a', i) + "!!";
    if (text.IndexOf('!', 1, i) != -1 || text.IndexOf('!', 1, i + 2) != i + 1)
        throw new Exception("String slice");
}
Console.WriteLine("Integral searches passed");

[MethodImpl(MethodImplOptions.NoInlining)]
static void Check<T>(T needle) where T : struct, IEquatable<T>
{
    foreach (int start in new[] { 0, 1, 3, 7 })
        for (int count = 0; count <= 65; count++)
        {
            var data = new T[start + count + 1];
            if (start != 0) data[start - 1] = needle;
            data[start + count] = needle;
            if (Array.IndexOf(data, needle, start, count) != -1)
                throw new Exception("Search outside the requested range");
            // Add matches from right to left. Every index must be preferred
            // over all later matches, including across a vector boundary.
            for (int i = count - 1; i >= 0; --i)
            {
                data[start + i] = needle;
                if (Array.IndexOf(data, needle, start, count) != start + i ||
                    Array.LastIndexOf(data, needle, start + count - 1, count) != start + count - 1)
                    throw new Exception("Wrong match");
            }
        }
}
