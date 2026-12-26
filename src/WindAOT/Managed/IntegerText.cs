using System.Globalization;
using System.Numerics;

namespace WindAOT.Managed;

internal static class IntegerText
{
    // Decimal integer syntax, including the NumberStyles.Integer whitespace
    // and sign flags. More elaborate grouping or currency formats need a binder.
    internal static BigInteger Parse(ReadOnlySpan<char> text, NumberStyles style, NumberFormatInfo format)
    {
        if ((style & ~NumberStyles.Integer) != 0) throw new NotSupportedException();
        int first = 0, last = text.Length;
        if ((style & NumberStyles.AllowLeadingWhite) != 0)
            while (first < last && Space(text[first])) ++first;
        if ((style & NumberStyles.AllowTrailingWhite) != 0)
            while (first < last && Space(text[last - 1])) --last;
        bool negative = false;
        if ((style & NumberStyles.AllowLeadingSign) != 0 && first < last && text[first] is '+' or '-')
            negative = text[first++] == '-';
        if (first == last) throw new FormatException();
        BigInteger number = BigInteger.Zero;
        for (int i = first; i < last; ++i)
        {
            int digit = text[i] - '0';
            if ((uint)digit > 9) throw new FormatException();
            number = number * 10 + digit;
        }
        return negative ? -number : number;
    }

    private static bool Space(char ch) => ch == ' ' || ch is >= '\t' and <= '\r';
}
