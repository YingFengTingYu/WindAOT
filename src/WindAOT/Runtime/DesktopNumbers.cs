namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopNumbers = """
        static bool parse_integer_bits(const Text& raw, uint32_t style, int width, bool sign, uint64_t& out, bool& overflow) {
            out = 0; overflow = false;
            Text s = trim_wide(raw, {}, style & 3u);
            if (s.empty()) return false;
            int radix = (style & 512) ? 16 : (style & 1024) ? 2 : 10;
            size_t i = 0;
            bool negative = radix == 10 && (style & 4) && s[0] == L'-';
            if (negative || (radix == 10 && (style & 4) && s[0] == L'+')) ++i;
            uint64_t maximum = width == 64 ? UINT64_MAX : (uint64_t(1) << width) - 1;
            uint64_t limit = sign && radix == 10 ? (maximum >> 1) + unsigned(negative) : maximum;
            uint64_t n = 0;
            bool digits = false;
            for (; i < s.size(); ++i) {
                if ((style & 64) && s[i] == ',' && digits) continue;
                int d = hex_digit(s[i]);
                if (d < 0 || d >= radix) return false;
                if (n > (limit - d) / radix) { overflow = true; return false; }
                n = n * radix + d;
                digits = true;
            }
            if (!digits) return false;
            if (negative && n && !sign) { overflow = true; return false; }
            out = (negative ? uint64_t(0) - n : n) & maximum;
            return true;
        }
        template<class U> static bool try_integer(const Text& s, uint32_t style, bool sign, byte* dest, bool required) {
            uint64_t bits; bool overflow;
            bool ok = parse_integer_bits(s, style, int(sizeof(U)*8), sign, bits, overflow);
            if (!ok && required) raise(overflow ? E_OverflowException : E_FormatException);
            store<U>(dest, U(bits));
            return ok;
        }
        template<class U> static U parse_integer(const Text& s, uint32_t style, bool sign) {
            U value;
            try_integer<U>(s, style, sign, addr(value), true);
            return value;
        }
        template<class F> static bool try_real(const Text& raw, uint32_t flags, byte* dest) {
            Text s = trim_wide(raw, {}, flags & 3u);
            if (flags & 64u) s.erase(std::remove(s.begin(), s.end(), L','), s.end());
            wchar_t* end = nullptr;
            F f = F(std::wcstod(s.c_str(), &end));
            bool ok = end != s.c_str() && end == s.c_str() + s.size();
            store<F>(dest, ok ? f : F(0));
            return ok;
        }
        struct EnumEntry { uint64_t value; const wchar_t* name; };
        struct EnumInfo {
            const EnumEntry* entries;
            uint32_t count, width;
            bool sign, flags;
        };
        // Return the exception type so Parse and TryParse use the same conversion.
        static uint32_t enum_parse(const EnumInfo& e, Ref text, bool ignore, uint64_t& bits) {
            bits = 0;
            if (!text) return E_ArgumentNullException;
            Text s = trim_wide(wide(text), {}, 1);
            if (s.empty()) return E_ArgumentException;
            if (s.front() == '-' || s.front() == '+' || digit_ascii(s.front())) {
                // Integer parsing accepts trailing ASCII whitespace followed by NULs.
                s.resize(s.find_last_not_of(L'\0') + 1);
                s.resize(s.find_last_not_of(L" \t\r\n\v\f") + 1);
                bool overflow;
                if (parse_integer_bits(s, 4, e.width*8, e.sign, bits, overflow)) return 0;
                // Reject malformed input even if its numeric prefix already overflowed.
                if (overflow && s.find_first_not_of(L"0123456789", 1) == Text::npos) return E_OverflowException;
            }
            size_t start = 0;
            uint64_t value = 0;
            for (;;) {
                auto end = s.find(',', start);
                Text word = trim_wide(s.substr(start, end - start));
                if (word.empty()) return E_ArgumentException;
                bool matched = false;
                for (uint32_t i = 0; i < e.count; ++i) {
                    const wchar_t* name = e.entries[i].name;
                    if (ignore ? CompareStringOrdinal(word.data(), int(word.size()), name, -1, TRUE) == CSTR_EQUAL : word == name) {
                        value |= e.entries[i].value;
                        matched = true;
                        break;
                    }
                }
                if (!matched) return E_ArgumentException;
                if (end == Text::npos) { bits = value; return 0; }
                start = end + 1;
            }
        }
        template<class T> static T enum_value(const EnumInfo& e, Ref name, bool ignore) {
            uint64_t bits;
            if (uint32_t failure = enum_parse(e, name, ignore, bits)) raise(failure);
            return T(bits);
        }
        template<class T> static Ref enum_box(uint32_t type, const EnumInfo& e, Ref name, bool ignore) {
            T value = enum_value<T>(e, name, ignore);
            if (error) return nullptr;
            Ref box = allocate(type, sizeof(T));
            if (box) store<T>(data(box), value);
            return box;
        }
        template<class T> static bool enum_try(const EnumInfo& e, Ref name, bool ignore, byte* dest) {
            uint64_t bits;
            bool ok = enum_parse(e, name, ignore, bits) == 0;
            store<T>(dest, T(bits));
            return ok;
        }
        static bool enum_defined(const EnumInfo& e, uint64_t bits) {
            if (e.width < 8) bits &= (uint64_t(1) << (8 * e.width)) - 1;
            uint32_t first = 0, end = e.count;
            while (first < end) {
                const uint32_t middle = first + (end - first) / 2;
                if (e.entries[middle].value < bits) first = middle + 1;
                else end = middle;
            }
            return first < e.count && e.entries[first].value == bits;
        }
        static Ref enum_text(const EnumInfo& e, uint64_t bits, Ref spec) {
            if (e.width < 8) bits &= (uint64_t(1) << (8*e.width)) - 1;
            wchar_t code = spec && spec->length ? wchar_t(char_at(spec,0)) : L'G';
            if (code == 'X' || code == 'x') {
                wchar_t buf[32] = {};
                std::swprintf(buf, 32, L"%0*llX", int(2*e.width), static_cast<unsigned long long>(bits));
                return from_wide(buf);
            }
            if (code != 'D' && code != 'd') {
                for (uint32_t i = 0; i < e.count; ++i) if (e.entries[i].value == bits) return from_wide(e.entries[i].name);
                if (e.flags || code == 'F' || code == 'f') {
                    uint64_t rest = bits;
                    Text s;
                    for (uint32_t i = e.count; i != 0 && rest; --i) {
                        auto& v = e.entries[i - 1];
                        if (v.value && (rest & v.value) == v.value) {
                            s = Text(v.name) + (s.empty() ? Text() : L", " + s);
                            rest &= ~v.value;
                        }
                    }
                    if (!rest && !s.empty()) return from_wide(s);
                }
            }
            if (e.sign && e.width < 8 && (bits & (uint64_t(1) << (8*e.width-1)))) bits |= UINT64_MAX << (8*e.width);
            return integer_string<uint64_t>(bits, e.sign, nullptr);
        }
        template<class T> static Ref enum_values(const EnumInfo& e, uint32_t type) {
            Ref r = new_array(type, e.count, sizeof(T));
            if (r) for (uint32_t i = 0; i < e.count; ++i) store<T>(data(r) + i * sizeof(T), T(e.entries[i].value));
            return r;
        }
        static bool has_flag(Ref a, Ref b) {
            if (!b) { raise(E_ArgumentNullException); return false; }
            if (a->type != b->type) { raise(E_ArgumentException); return false; }
            for (size_t i = 0; i < a->bytes; ++i) if ((data(a)[i] & data(b)[i]) != data(b)[i]) return false;
            return true;
        }
        """;
}
