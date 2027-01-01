#pragma once
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <limits>
#include <string>

// The older UCRT rounds exact midpoints away from zero. Use the binary
// significand to recognize ties without rounding a scaled float again.
// Only an odd last digit can need adjustment on these CRTs.
template<class Float>
inline void dn2cpp_msvc_even_digit(std::string& text, Float value, bool scientific, int digits)
{
    size_t mark = scientific ? text.find('e') : text.size();
    if (!mark || mark == std::string::npos || value == 0 || !(text[mark - 1] & 1)) return;
    int unit = (scientific ? std::atoi(text.c_str() + mark + 1) : 0) - digits;
    int exponent;
    double fraction = std::frexp(std::abs(static_cast<double>(value)), &exponent);
    const int bits = std::numeric_limits<Float>::digits;
    uint64_t mantissa = static_cast<uint64_t>(std::ldexp(fraction, bits));
    exponent -= bits;
    while (!(mantissa & 1)) { mantissa >>= 1; ++exponent; }
    // A tie means 2 * value / 10^unit is an odd integer.
    if (exponent + 1 != unit) return;
    for (int i = 0; i < unit; ++i)
    {
        if (mantissa % 5) return;
        mantissa /= 5;
    }
    --text[mark - 1];
}
