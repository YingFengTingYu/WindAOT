using System.Text;

namespace WindAOT.Managed;

// StreamReader supplies arbitrary chunks. Retain only an unfinished scalar
// between calls and let the encoding handle invalid sequences and final EOF.
internal sealed class TextDecoder(Encoding encoding)
{
    private readonly byte[] remainder = new byte[3];
    private int count;

    internal static TextDecoder Create(Encoding encoding) => new(encoding);

    // Windows encodings store the code page in the low 16 bits. Bit 16
    // suppresses the BOM and bit 31 requests exception fallback.
    internal static ReadOnlySpan<byte> Preamble(int tag)
    {
        if ((tag & 0x10000) != 0) return [];
        return (tag & 0xffff) switch
        {
            65001 => [0xef, 0xbb, 0xbf],
            1200 => [0xff, 0xfe],
            1201 => [0xfe, 0xff],
            12000 => [0xff, 0xfe, 0, 0],
            12001 => [0, 0, 0xfe, 0xff],
            _ => []
        };
    }

    internal static byte[] PreambleBytes(int tag) => Preamble(tag).ToArray();

    internal static int MaxCharCount(int tag, int bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        return (tag & 0xffff) switch
        {
            1200 or 1201 => bytes / 2 + (bytes & 1) + 1,
            12000 or 12001 => bytes / 2 + 2,
            20127 => bytes,
            _ => bytes < int.MaxValue ? bytes + 1 : throw new ArgumentOutOfRangeException(nameof(bytes))
        };
    }

    private static int Complete(ReadOnlySpan<byte> bytes, int codePage)
    {
        int length = bytes.Length;
        if (codePage is 12000 or 12001) return length & ~3;
        if (codePage is 1200 or 1201)
        {
            length &= ~1;
            if (length != 0 && bytes[length - (codePage == 1200 ? 1 : 2)] is >= 0xd8 and <= 0xdb)
                length -= 2;
            return length;
        }
        if (codePage != 65001 || length == 0) return length;
        int i = length - 1;
        while (i > 0 && length - i < 4 && (bytes[i] & 0xc0) == 0x80) --i;
        int lead = bytes[i];
        if (lead is < 0xc2 or > 0xf4) return length;
        int required = lead < 0xe0 ? 2 : lead < 0xf0 ? 3 : 4;
        if (length - i >= required) return length;
        if (i + 1 < length)
        {
            int next = bytes[i + 1];
            if (lead == 0xe0 && next < 0xa0 || lead == 0xed && next > 0x9f ||
                lead == 0xf0 && next < 0x90 || lead == 0xf4 && next > 0x8f) return length;
        }
        return i;
    }

    public void Reset() => count = 0;

    public int GetChars(byte[] bytes, int index, int length, char[] chars, int dest) =>
        GetChars(bytes, index, length, chars, dest, false);

    public int GetChars(byte[] bytes, int index, int length, char[] chars, int dest, bool flush)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(chars);
        return GetChars(bytes.AsSpan(index, length), chars.AsSpan(dest), flush);
    }

    public int GetChars(ReadOnlySpan<byte> input, Span<char> output, bool flush)
    {
        if (count != 0)
        {
            byte[] joined = new byte[checked(count + input.Length)];
            remainder.AsSpan(0, count).CopyTo(joined);
            input.CopyTo(joined.AsSpan(count));
            input = joined;
        }
        int end = flush ? input.Length : Complete(input, encoding.CodePage);
        string text = encoding.GetString(input[..end]);
        text.AsSpan().CopyTo(output);
        input[end..].CopyTo(remainder);
        count = input.Length - end;
        return text.Length;
    }
}
