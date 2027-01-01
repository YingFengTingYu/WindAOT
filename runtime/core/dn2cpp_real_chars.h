#pragma once
#include "dn2cpp_core.h"

// The v141 STL declares the precision overload of to_chars as deleted.
#if (__cplusplus >= 201703L || (defined(_MSVC_LANG) && _MSVC_LANG >= 201703L)) && \
    (!defined(_MSC_VER) || _MSC_VER >= 1920)
#define DN2CPP_REAL_CHARCONV
#include <charconv>
#else
#include <cmath>
#include <locale>
#include <sstream>
#if defined(_MSC_VER) && _MSC_VER < 1920 && !defined(DN2CPP_WINDOWS_APP)
#include "platform/windows/dn2cpp_legacy_numbers.h"
#endif
#endif

// Callers have already handled NaN and infinity. They expect an ASCII point
// and a lowercase exponent, irrespective of the process locale.
template<class Float>
inline char* dn2cpp_real_chars(char* begin, char* end, Float value, bool scientific, int precision = -1)
{
#ifdef DN2CPP_REAL_CHARCONV
    auto style = scientific ? std::chars_format::scientific : std::chars_format::fixed;
    auto result = precision < 0 ? std::to_chars(begin, end, value, style)
                               : std::to_chars(begin, end, value, style, precision);
    if (result.ec != std::errc()) dn2cpp_throw_invalid_operation();
    return result.ptr;
#else
    // Without a requested precision, choose the first scientific representation
    // that round-trips at the source type's precision.
    std::ostringstream out;
    out.imbue(std::locale::classic());
    out.setf(scientific ? std::ios::scientific : std::ios::fixed, std::ios::floatfield);
    const int limit = precision < 0 ? std::numeric_limits<Float>::max_digits10 - 1 : precision;
    // Above the minimum normal, the spacing just below a power of two
    // is half the spacing above it. At the minimum normal it is equal.
    int exponent;
    const bool asymmetric = precision < 0 && scientific
        && std::abs(value) > (std::numeric_limits<Float>::min)()
        && std::frexp(std::abs(value), &exponent) == Float(0.5);
    for (int digits = precision < 0 ? 0 : precision; digits <= limit; ++digits)
    {
        std::string text;
#if defined(_MSC_VER) && _MSC_VER < 1920 && !defined(DN2CPP_WINDOWS_APP)
        // v141 num_put treats scientific precision zero as six. A trial
        // with one significant digit must not accept those extra digits.
        if (digits == 0 && scientific)
        {
            char one[16];
            int n = std::snprintf(one, sizeof(one), "%.0e", static_cast<double>(value));
            if (n < 0 || n >= static_cast<int>(sizeof(one))) dn2cpp_throw_invalid_operation();
            text.assign(one, n);
        }
        else
#endif
        {
            out.str(std::string());
            out.precision(digits);
            out << value;
            text = out.str();
        }
#if defined(_MSC_VER) && _MSC_VER < 1920 && !defined(DN2CPP_WINDOWS_APP)
        dn2cpp_msvc_even_digit(text, value, scientific, digits);
#endif
        if (precision < 0 && digits < limit)
        {
            std::istringstream in(text);
            in.imbue(std::locale::classic());
            Float parsed = 0;
            in >> parsed;
            // A failed extraction may saturate to the finite limit and
            // compare equal even though this decimal would overflow.
            if (!in || parsed != value)
            {
                // The nearest decimal can miss on the narrow side while
                // the next greater magnitude still rounds to value. A
                // carry from 9 would end in zero and was tested earlier
                // at a shorter precision.
                if (!asymmetric || std::abs(parsed) >= std::abs(value)) continue;
                const size_t mark = text.find('e');
                if (mark == std::string::npos || mark == 0 || text[mark - 1] == '9') continue;
                ++text[mark - 1];
                in.clear();
                in.str(text);
                in >> parsed;
                if (!in || parsed != value) continue;
            }
        }
        if (!out || text.size() > static_cast<size_t>(end - begin)) dn2cpp_throw_invalid_operation();
        std::memcpy(begin, text.data(), text.size());
        return begin + text.size();
    }
    dn2cpp_throw_invalid_operation();
#endif
}
#undef DN2CPP_REAL_CHARCONV
