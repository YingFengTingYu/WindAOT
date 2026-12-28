using System.Buffers;
using System.Text;
using System.Text.Unicode;

// Fixed bytes keep the UTF-8 decoder independent of the encoder being tested.
byte[] mixed = [
    0xe7, 0xae, 0xa1, 0xe9, 0x81, 0x93, 0xf0, 0x9f, 0x94, 0x86,
    0xc3, 0xa9, 0xc3, 0xb1, 65, 66, 67, 68, 69, 70, 71, 72,
    0xe4, 0xb8, 0xad, 0xe6, 0x96, 0x87, 0xc2, 0xa9, 0xf4, 0x8f, 0xbf, 0xbf, 0
];
const string decoded = "管道🔆éñABCDEFGH中文©\U0010ffff\0";
int checks = 0;
void Require(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    if (!ok) throw new InvalidOperationException($"UTF-8 check at line {line}, index {checks}");
    checks++;
}

char[] output = new char[128];
byte[] encoded = new byte[128];
for (int offset = 0; offset < 4; ++offset)
{
    for (int prefix = 0; prefix <= 33; ++prefix)
    {
        string expected = new string('x', prefix) + decoded;
        byte[] data = new byte[offset + prefix + mixed.Length];
        data.AsSpan(offset, prefix).Fill((byte)'x');
        mixed.CopyTo(data, offset + prefix);
        ReadOnlySpan<byte> input = data.AsSpan(offset);
        Require(Utf8.IsValid(input));
        Require(Encoding.UTF8.GetCharCount(input) == expected.Length);
        Require(Encoding.UTF8.GetString(input) == expected);
        Require(Encoding.UTF8.GetBytes(expected).AsSpan().SequenceEqual(input));
        for (int capacity = 0; capacity <= input.Length; ++capacity)
        {
            encoded[offset + capacity] = 0xff;
            var status = Utf8.FromUtf16(expected, encoded.AsSpan(offset, capacity), out int chars, out int bytes, false, true);
            int count = capacity;
            while (count < input.Length && (input[count] & 0xc0) == 0x80) count--;
            Require(status == (capacity == input.Length ? OperationStatus.Done : OperationStatus.DestinationTooSmall));
            Require(bytes == count && encoded[offset + capacity] == 0xff);
            Require(encoded.AsSpan(offset, bytes).SequenceEqual(input[..count]));
            Require(chars == Encoding.UTF8.GetCharCount(input[..count]));
        }
        for (int capacity = 0; capacity <= expected.Length; ++capacity)
        {
            output[capacity + 1] = '#';
            var status = Utf8.ToUtf16(input, output.AsSpan(1, capacity), out int bytes, out int chars, false, true);
            int count = capacity;
            if (count > 0 && char.IsHighSurrogate(expected[count - 1])) count--;
            Require(status == (capacity == expected.Length ? OperationStatus.Done : OperationStatus.DestinationTooSmall));
            Require(chars == count && output[capacity + 1] == '#');
            Require(output.AsSpan(1, chars).SequenceEqual(expected.AsSpan(0, count)));
            Require(bytes == Encoding.UTF8.GetByteCount(expected.AsSpan(0, count)));
        }
    }
}

byte[][] invalid = [
    [0x80], [0xc0, 0x80], [0xe0, 0x9f, 0xbf], [0xed, 0xa0, 0x80],
    [0xf4, 0x90, 0x80, 0x80], [0xf5, 0x80, 0x80, 0x80], [0xe2, 0x82, 0x41]
];
string[] replacements = ["\ufffd", "\ufffd\ufffd", "\ufffd\ufffd\ufffd", "\ufffd\ufffd\ufffd",
    "\ufffd\ufffd\ufffd\ufffd", "\ufffd\ufffd\ufffd\ufffd", "\ufffdA"];
for (int i = 0; i < invalid.Length; ++i)
{
    byte[] bad = invalid[i];
    for (int prefix = 0; prefix <= 17; ++prefix)
    {
        byte[] data = new byte[prefix + bad.Length];
        bad.CopyTo(data, prefix);
        Require(!Utf8.IsValid(data));
        Require(Encoding.UTF8.GetString(data) == new string('\0', prefix) + replacements[i]);
        var status = Utf8.ToUtf16(data, output, out int used, out int written, false, false);
        Require(status == OperationStatus.InvalidData && used == prefix && written == prefix);
    }
}
for (int missing = 1; missing <= 3; ++missing)
{
    var truncated = mixed.AsSpan(0, 10 - missing);
    var status = Utf8.ToUtf16(truncated, output, out int used, out int written, false, false);
    Require(status == OperationStatus.NeedMoreData && used == 6 && written == 2);
    status = Utf8.ToUtf16(truncated, output, out used, out written, true, true);
    Require(status == OperationStatus.Done && used == truncated.Length && written == 3 && output[2] == '\ufffd');
}
Console.WriteLine($"UTF-8 checks = {checks}");
