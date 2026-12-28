static class Program
{
    static int Main()
    {
        int byteOrder = 0, charOrder = 0, byteEquality = 0, charEquality = 0, prefix = 0, cases = 0;
        // Differing data offsets keep both the scalar and vector tails unaligned.
        var b1 = new byte[264];
        var b2 = new byte[264];
        var c1 = new char[264];
        var c2 = new char[264];
        for (int i = 0; i < b1.Length; i++)
        {
            b1[i] = b2[i] = 0x32;
            c1[i] = c2[i] = '\u2132';
        }
        for (int length = 0; length <= 257; length++)
        {
            if (length > 80 && (length < 126 || length > 129) && length < 254) continue;
            for (int start = 0; start < 4; start++)
            {
                ReadOnlySpan<byte> bytes = b1.AsSpan(start, length);
                ReadOnlySpan<byte> otherBytes = b2.AsSpan(3 - start, length);
                ReadOnlySpan<char> chars = c1.AsSpan(start, length);
                ReadOnlySpan<char> otherChars = c2.AsSpan(3 - start, length);
                if (!bytes.SequenceEqual(otherBytes)) byteEquality++;
                if (!chars.SequenceEqual(otherChars)) charEquality++;
                if (bytes.SequenceCompareTo(otherBytes) != 0 || bytes.SequenceCompareTo(b2.AsSpan(0, length + 1)) >= 0) byteOrder++;
                if (chars.SequenceCompareTo(otherChars) != 0 || chars.SequenceCompareTo(c2.AsSpan(0, length + 1)) >= 0) charOrder++;
                if (bytes.CommonPrefixLength(otherBytes) != length || chars.CommonPrefixLength(otherChars) != length) prefix++;
                for (int i = 0; i < length; i++)
                {
                    int j = 3 - start + i;
                    b2[j] = 0xfe;
                    c2[j] = (i & 1) == 0 ? '\uf132' : '\u21fe';
                    if (bytes.SequenceCompareTo(otherBytes) >= 0 || otherBytes.SequenceCompareTo(bytes) <= 0) byteOrder++;
                    if (chars.SequenceCompareTo(otherChars) >= 0 || otherChars.SequenceCompareTo(chars) <= 0) charOrder++;
                    if (bytes.SequenceEqual(otherBytes)) byteEquality++;
                    if (chars.SequenceEqual(otherChars)) charEquality++;
                    if (bytes.CommonPrefixLength(otherBytes) != i || chars.CommonPrefixLength(otherChars) != i) prefix++;
                    b2[j] = 0x32;
                    c2[j] = '\u2132';
                    cases++;
                }
            }
        }
        Console.WriteLine(cases);
        Console.WriteLine(byteOrder);
        Console.WriteLine(charOrder);
        Console.WriteLine(byteEquality);
        Console.WriteLine(charEquality);
        Console.WriteLine(prefix);
        return (byteOrder | charOrder | byteEquality | charEquality | prefix) == 0 ? 0 : 1;
    }
}
