namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string Formatting = """
        // Numeric output is invariant. Use enough significant digits to round-trip, then
        // choose the .NET-style fixed/exponent range for the input precision.
        static float parse_decimal(const char* s, float) { return std::strtof(s, nullptr); }
        static double parse_decimal(const char* s, double) { return std::strtod(s, nullptr); }
        template<class F> static void decimal_text(char* buffer, size_t capacity, F value) {
            if (!std::isfinite(value)) {
                std::snprintf(buffer, capacity, "%s", std::isnan(value) ? "NaN" : value < 0 ? "-Infinity" : "Infinity");
                return;
            }
            const int digits = std::numeric_limits<F>::max_digits10;
            for (int p = 1; p <= digits; ++p) {
                std::snprintf(buffer, capacity, "%.*G", p, double(value));
                if (parse_decimal(buffer, value) == value) {
                    const char* e = std::strchr(buffer, 'E');
                    if (e && e[1] == '+' && std::atoi(e + 1) < digits) {
                        // Preserve the shortest round-tripping decimal. Printing
                        // the binary value again with %.0f can add spurious digits.
                        const int width = std::atoi(e + 1) + 1;
                        char* start = buffer + (buffer[0] == '-');
                        char* out = start;
                        for (const char* in = start; in < e; ++in)
                            if (*in != '.') *out++ = *in;
                        while (out < start + width) *out++ = '0';
                        *out = 0;
                    }
                    break;
                }
            }
        }
        template<class F> static void write_decimal(F value) {
            char buffer[64] = {};
            decimal_text(buffer, sizeof(buffer), value);
            std::fputs(buffer, stdout);
        }
        static int format_precision(Ref spec, int fallback) {
            if (!spec || spec->length < 2) return fallback;
            int result = 0;
            for (uint32_t i = 1; i < spec->length; ++i) {
                int n = int(char_at(spec, i)) - '0';
                if (n < 0 || n > 9 || result * 10 + n > 99) {
                    raise(E_FormatException); return 0;
                }
                result = result * 10 + n;
            }
            return result;
        }
        template<size_t N> static Ref grouped_decimal(const char (&text)[N]) {
            char result[N + N / 3 + 1];
            size_t first = text[0] == '-' ? 1 : 0, end = first, n = 0;
            while (text[end] >= '0' && text[end] <= '9') ++end;
            for (size_t i = 0; text[i]; ++i) {
                if (i > first && i < end && (end - i) % 3 == 0) result[n++] = ',';
                result[n++] = text[i];
            }
            result[n] = 0;
            return text_from_utf8(result);
        }
        template<class F> static Ref decimal_string(F value, Ref format) {
            char buffer[430] = {};
            uint16_t code = format && format->length ? char_at(format, 0) : 'G';
            if (code == 'f' || code == 'F' || code == 'n' || code == 'N') {
                int p = format_precision(format, 2);
                if (error) return nullptr;
                if (std::isfinite(value)) std::snprintf(buffer, sizeof(buffer), "%.*f", p, double(value));
                else decimal_text(buffer, sizeof(buffer), value);
                if (code == 'n' || code == 'N') return grouped_decimal(buffer);
            } else if ((code == 'G' || code == 'R' || code == 'g' || code == 'r') && (!format || format->length <= 1)) {
                decimal_text(buffer, sizeof(buffer), value);
                char* e = std::strchr(buffer, 'E');
                if (e && (code == 'g' || code == 'r')) *e = 'e';
            } else { raise(E_FormatException); return nullptr; }
            return text_from_utf8(buffer);
        }
        template<class U> static Ref integer_string(U value, bool is_signed, Ref format) {
            uint16_t code = format && format->length ? char_at(format, 0) : 'D';
            int precision;
            if (code == '0') {
                if (format->length > 99) { raise(E_FormatException); return nullptr; }
                for (uint32_t i = 1; i < format->length; ++i)
                    if (char_at(format, i) != '0') { raise(E_FormatException); return nullptr; }
                precision = int(format->length);
                code = 'D';
            } else precision = format_precision(format, code == 'N' || code == 'n' || code == 'F' || code == 'f' ? 2 : 1);
            if (error) return nullptr;
            char buffer[128] = {};
            if (code == 'X' || code == 'x') {
                std::snprintf(buffer, sizeof(buffer), code == 'X' ? "%0*llX" : "%0*llx",
                    precision, static_cast<unsigned long long>(value));
            } else if (code == 'n' || code == 'N' || code == 'f' || code == 'F') {
                bool negative = is_signed && signed_bits(value) < 0;
                U magnitude = negative ? U(0 - value) : value;
                std::snprintf(buffer, sizeof(buffer), "%s%llu", negative ? "-" : "",
                    static_cast<unsigned long long>(magnitude));
                if (precision) {
                    const size_t n = std::strlen(buffer);
                    buffer[n] = '.';
                    std::memset(buffer + n + 1, '0', size_t(precision));
                }
                if (code == 'n' || code == 'N') return grouped_decimal(buffer);
            } else if (code == 'D' || code == 'd' || ((code == 'G' || code == 'g') && format->length == 1)) {
                if (is_signed) {
                    bool negative = signed_bits(value) < 0;
                    if (negative) buffer[0] = '-';
                    std::snprintf(buffer + (negative ? 1 : 0), sizeof(buffer) - 1, "%0*llu", precision,
                        static_cast<unsigned long long>(negative ? U(0 - value) : value));
                } else std::snprintf(buffer, sizeof(buffer), "%0*llu", precision, static_cast<unsigned long long>(value));
            } else { raise(E_FormatException); return nullptr; }
            return text_from_utf8(buffer);
        }
        static Ref padded(Ref s, uint32_t alignment) {
            uint32_t width = signed_bits(alignment) < 0 ? 0u - alignment : alignment;
            uint32_t n = s ? s->length : 0;
            if (width <= n) return s;
            Ref output = char_string(32, width);
            if (output && n) {
                uint32_t offset = signed_bits(alignment) < 0 ? 0 : width - n;
                std::memcpy(data(output) + offset * 2, data(s), n * 2);
            }
            return output;
        }
        """;
}
