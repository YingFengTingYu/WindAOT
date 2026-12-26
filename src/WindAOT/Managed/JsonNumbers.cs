namespace WindAOT.Managed;

internal sealed partial class JsonOutput
{
    internal void Single(float value) => Real(BitConverter.SingleToUInt32Bits(value), 23, 127, 9);
    internal void Double(double value) => Real(BitConverter.DoubleToUInt64Bits(value), 52, 1023, 17);

    // An exact decimal expansion fits in 86 base-10^9 words, including the
    // half-ULP boundaries of a subnormal double. Reuse the scratch array.
    private const uint Radix = 1_000_000_000;
    private uint[]? scratch;

    // Return the integer digits of value * 2^exponent. For a negative
    // exponent we multiply by 5^-exponent and move the decimal point later.
    private static int Expand(uint[] words, ulong value, int exponent)
    {
        int count = 0;
        do
        {
            words[count++] = (uint)(value % Radix);
            value /= Radix;
        } while (value != 0);
        int left = Math.Abs(exponent);
        int step = exponent < 0 ? 12 : 29;
        while (left != 0)
        {
            uint factor;
            if (left >= step)
            {
                factor = exponent < 0 ? 244140625u : 536870912u; // 5^12 or 2^29
                left -= step;
            }
            else
            {
                factor = 1;
                for (int i = 0; i < left; ++i) factor *= exponent < 0 ? 5u : 2u;
                left = 0;
            }
            ulong carry = 0;
            for (int i = 0; i < count; ++i)
            {
                ulong product = (ulong)words[i] * factor + carry;
                words[i] = (uint)(product % Radix);
                carry = product / Radix;
            }
            if (carry != 0) words[count++] = (uint)carry;
        }
        return count;
    }

    private static ulong Prefix(uint[] words, int count, int skip, out bool tail)
    {
        int first = skip / 9;
        uint divisor = 1;
        for (int i = 0; i < skip % 9; ++i) divisor *= 10;
        tail = words[first] % divisor != 0;
        for (int i = 0; i < first && !tail; ++i) tail = words[i] != 0;
        ulong result = 0;
        for (int i = count - 1; i > first; --i) result = result * Radix + words[i];
        return result * (Radix / divisor) + words[first] / divisor;
    }

    private void Real(ulong bits, int fraction, int bias, int precision)
    {
        int mask = 2 * bias + 1;
        int field = (int)(bits >> fraction) & mask;
        if (field == mask) throw new ArgumentException("Non-finite numbers are not valid JSON.");
        if ((bits >> fraction) > (uint)mask) Put('-');
        ulong unit = 1UL << fraction;
        ulong significand = bits & (unit - 1);
        bool asymmetric = field > 1 && significand == 0;
        if (field != 0) significand |= unit;
        if (significand == 0) { Put('0'); return; }
        int exponent = Math.Max(field, 1) - bias - fraction;
        if (exponent <= 0 && exponent >= -fraction && (significand >> -exponent << -exponent) == significand)
        {
            UInt64(significand >> -exponent);
            return;
        }

        // Exact midpoints bound the decimals that round to this binary value.
        // At a power of two the gap below is half the gap above. Endpoints
        // belong to the interval only for an even binary significand.
        bool even = (significand & 1) == 0;
        ulong center = significand * 4;
        exponent -= 2;
        uint[] words = scratch ??= new uint[86];
        int count = Expand(words, center, exponent);
        int skip = (count - 1) * 9 - (precision + 1);
        for (uint top = words[count - 1]; top != 0; top /= 10) ++skip;
        skip = Math.Max(0, skip);
        int power = Math.Min(0, exponent) + skip;
        ulong value = Prefix(words, count, skip, out bool tail);
        count = Expand(words, center - (asymmetric ? 1u : 2u), exponent);
        ulong low = Prefix(words, count, skip, out bool lowTail);
        if (lowTail || !even) ++low;
        count = Expand(words, center + 2, exponent);
        ulong high = Prefix(words, count, skip, out bool highTail);
        if (!highTail && !even) --high;

        // One more digit than the round-trip bound is enough to decide
        // rounding. Coarsen the interval while it contains a multiple of 10.
        ulong last = 0;
        while ((low + 9) / 10 <= high / 10)
        {
            low = (low + 9) / 10;
            high /= 10;
            tail |= last != 0;
            last = value % 10;
            value /= 10;
            ++power;
        }
        if (last > 5 || last == 5 && (tail || (value & 1) != 0)) ++value;
        Digits(Math.Clamp(value, low, high), power, precision);
    }

    private void Digits(ulong value, int power, int precision)
    {
        ulong place = 1;
        int count = 1;
        while (value / place >= 10) { place *= 10; ++count; }
        int exponent = count - 1 + power;
        bool scientific = exponent < -4 || exponent >= precision;
        int point = scientific ? 1 : count + power;
        if (point <= 0)
        {
            Ascii("0.");
            for (int i = point; i < 0; ++i) Put('0');
        }
        for (int i = 0; i < count; ++i)
        {
            if (i > 0 && i == point) Put('.');
            Put((char)('0' + value / place));
            value %= place;
            place /= 10;
        }
        for (int i = count; i < point; ++i) Put('0');
        if (!scientific) return;
        Put('E');
        Put(exponent < 0 ? '-' : '+');
        int magnitude = Math.Abs(exponent);
        if (magnitude >= 100) Put((char)('0' + magnitude / 100));
        Put((char)('0' + magnitude / 10 % 10));
        Put((char)('0' + magnitude % 10));
    }
}
