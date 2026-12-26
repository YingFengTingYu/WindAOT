namespace WindAOT.Managed;

// The portable backend cannot rely on the target wchar_t size or the C locale.
// Decode to UTF-16 code units. Byte order belongs to the encoding, not the CPU.
internal sealed class PortableEncoding
{
    private readonly int codePage;
    private readonly bool preamble;

    private PortableEncoding(int codePage, bool preamble = true)
    {
        this.codePage = codePage;
        this.preamble = preamble;
    }

    public static PortableEncoding ASCII { get; } = new(20127, false);
    public static PortableEncoding UTF8 { get; } = new(65001);
    public static PortableEncoding Default { get; } = new(65001, false);
    public static PortableEncoding Unicode { get; } = new(1200);
    public static PortableEncoding BigEndianUnicode { get; } = new(1201);
    public int CodePage => codePage;
    public bool IsSingleByte => codePage == 20127;

    public byte[] GetPreamble()
    {
        if (!preamble) return [];
        if (codePage == 65001) return [0xef, 0xbb, 0xbf];
        if (codePage == 1200) return [0xff, 0xfe];
        return [0xfe, 0xff];
    }

    private static int Scalar(ReadOnlySpan<char> text, ref int index)
    {
        int first = text[index++];
        if (first is < 0xd800 or > 0xdfff) return first;
        if (first <= 0xdbff && index < text.Length && text[index] is >= '\udc00' and <= '\udfff')
            return 0x10000 + ((first - 0xd800) << 10) + (text[index++] - 0xdc00);
        return 0xfffd;
    }

    public int GetByteCount(string text)
    {
        if (text == null) throw new ArgumentNullException();
        return GetByteCount(text.AsSpan());
    }

    public int GetByteCount(ReadOnlySpan<char> text)
    {
        if (codePage == 20127) return text.Length;
        if (codePage != 65001) return checked(2 * text.Length);
        int bytes = 0;
        for (int index = 0; index < text.Length;)
        {
            int value = Scalar(text, ref index);
            bytes = checked(bytes + (value < 0x80 ? 1 : value < 0x800 ? 2 : value < 0x10000 ? 3 : 4));
        }
        return bytes;
    }

    public byte[] GetBytes(string text)
    {
        var result = new byte[GetByteCount(text)];
        GetBytes(text.AsSpan(), result);
        return result;
    }

    private void PutUnit(Span<byte> dest, ref int index, int unit)
    {
        bool little = codePage == 1200;
        dest[index++] = (byte)(little ? unit : unit >> 8);
        dest[index++] = (byte)(little ? unit >> 8 : unit);
    }

    public int GetBytes(ReadOnlySpan<char> text, Span<byte> dest)
    {
        if (dest.Length < GetByteCount(text)) throw new ArgumentException();
        int pos = 0;
        if (codePage == 20127)
        {
            for (int k = 0; k < text.Length; ++k)
                dest[pos++] = text[k] <= 127 ? (byte)text[k] : (byte)'?';
            return pos;
        }
        for (int index = 0; index < text.Length;)
        {
            int ch = Scalar(text, ref index);
            if (codePage != 65001)
            {
                if (ch >= 0x10000)
                {
                    ch -= 0x10000;
                    PutUnit(dest, ref pos, 0xd800 | (ch >> 10));
                    ch = 0xdc00 | (ch & 1023);
                }
                PutUnit(dest, ref pos, ch);
                continue;
            }
            if (ch < 0x80)
            {
                dest[pos++] = (byte)ch;
                continue;
            }
            if (ch < 0x800) dest[pos++] = (byte)(0xc0 | (ch >> 6));
            else
            {
                if (ch < 0x10000) dest[pos++] = (byte)(0xe0 | (ch >> 12));
                else
                {
                    dest[pos++] = (byte)(0xf0 | (ch >> 18));
                    dest[pos++] = (byte)(0x80 | ((ch >> 12) & 63));
                }
                dest[pos++] = (byte)(0x80 | ((ch >> 6) & 63));
            }
            dest[pos++] = (byte)(0x80 | (ch & 63));
        }
        return pos;
    }

    // One U+FFFD per maximal subpart. Leave the first invalid continuation
    // unconsumed so the following scalar can be decoded independently.
    private static int ReadUtf8(ReadOnlySpan<byte> bytes, ref int index)
    {
        byte lead = bytes[index++];
        if (lead < 0x80) return lead;
        if (lead is < 0xc2 or > 0xf4) return 0xfffd;
        int extra = lead < 0xe0 ? 1 : lead < 0xf0 ? 2 : 3;
        int scalar = lead & (63 >> extra);
        for (int k = 0; k < extra; ++k)
        {
            if (index == bytes.Length) return 0xfffd;
            byte next = bytes[index];
            if ((next & 0xc0) != 0x80) return 0xfffd;
            if (k == 0 && (lead == 0xe0 && next < 0xa0 || lead == 0xed && next > 0x9f ||
                           lead == 0xf0 && next < 0x90 || lead == 0xf4 && next > 0x8f)) return 0xfffd;
            ++index;
            scalar = (scalar << 6) | (next & 63);
        }
        return scalar;
    }

    private int ReadUnit(ReadOnlySpan<byte> bytes, int index) => codePage == 1200
        ? bytes[index] | bytes[index + 1] << 8
        : bytes[index] << 8 | bytes[index + 1];

    private int Decode(ReadOnlySpan<byte> bytes, Span<char> dest, bool countOnly)
    {
        int pos = 0;
        for (int index = 0; index < bytes.Length;)
        {
            int value;
            if (codePage == 20127)
            {
                int b = bytes[index++];
                value = b <= 127 ? b : '?';
            }
            else if (codePage == 65001) value = ReadUtf8(bytes, ref index);
            else if (bytes.Length - index < 2)
            {
                ++index;
                value = 0xfffd;
            }
            else
            {
                value = ReadUnit(bytes, index);
                index += 2;
                if (value is >= 0xd800 and <= 0xdfff)
                {
                    int low = bytes.Length - index >= 2 ? ReadUnit(bytes, index) : 0;
                    if (value < 0xdc00 && low is >= 0xdc00 and <= 0xdfff)
                    {
                        value = 0x10000 + ((value - 0xd800) << 10) + (low - 0xdc00);
                        index += 2;
                    }
                    else value = 0xfffd;
                }
            }
            if (!countOnly && dest.Length - pos < (value >= 0x10000 ? 2 : 1)) throw new ArgumentException();
            if (value >= 0x10000)
            {
                value -= 0x10000;
                if (!countOnly) dest[pos] = (char)(0xd800 | (value >> 10));
                ++pos;
                value = 0xdc00 | (value & 1023);
            }
            if (!countOnly) dest[pos] = (char)value;
            ++pos;
        }
        return pos;
    }

    public int GetCharCount(ReadOnlySpan<byte> bytes) => Decode(bytes, default, true);
    public int GetChars(ReadOnlySpan<byte> bytes, Span<char> chars) => Decode(bytes, chars, false);

    public string GetString(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[GetCharCount(bytes)];
        GetChars(bytes, chars);
        return new string((ReadOnlySpan<char>)chars);
    }

    public string GetString(byte[] bytes)
    {
        if (bytes == null) throw new ArgumentNullException();
        return GetString(bytes.AsSpan());
    }

    public string GetString(byte[] bytes, int offset, int count)
    {
        if (bytes == null) throw new ArgumentNullException();
        return GetString(bytes.AsSpan(offset, count));
    }
}
