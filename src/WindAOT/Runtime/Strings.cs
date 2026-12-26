namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string Strings = """
        static Ref new_string(size_t length) {
            if (length > INT32_MAX || length >= SIZE_MAX / 2) { error = &out_of_memory; return nullptr; }
            return allocate(string_type, 2 * (length + 1), uint32_t(length));
        }
        static uint16_t char_at(Ref s, uint32_t i) { return load<uint16_t>(data(s) + i * 2); }
        static Ref literal(Ref& cache, const uint16_t* units, size_t count) {
            if (!cache) {
                cache = new_string(count);
                if (cache) std::memcpy(data(cache), units, count * 2);
            }
            return cache;
        }
        static Ref text_from_utf8(const char* source) {
            Ref s = new_string(std::strlen(source));
            if (!s) return nullptr;
            auto p = reinterpret_cast<const byte*>(source);
            uint32_t n = 0;
            while (*p) {
                uint32_t ch = *p++;
                if (ch >= 128) {
                    int extra = ch >= 0xf0 ? 3 : ch >= 0xe0 ? 2 : 1;
                    const uint32_t min_value = extra == 1 ? 0x80 : extra == 2 ? 0x800 : 0x10000;
                    const bool valid_start = ch >= 0xc2 && ch <= 0xf4;
                    ch &= (1u << (6 - extra)) - 1;
                    for (int i = 0; i < extra; ++i) {
                        if ((*p & 0xc0) != 0x80) { ch = 0xfffd; break; }
                        ch = (ch << 6) | (*p++ & 63);
                    }
                    if (!valid_start || ch < min_value || ch > 0x10ffff || (ch >= 0xd800 && ch <= 0xdfff)) ch = 0xfffd;
                }
                if (ch > 0xffff) {
                    ch -= 0x10000;
                    store<uint16_t>(data(s) + n++ * 2, uint16_t(0xd800 | (ch >> 10)));
                    ch = 0xdc00 | (ch & 1023);
                }
                store<uint16_t>(data(s) + n++ * 2, uint16_t(ch));
            }
            s->length = n;
            return s;
        }
        static Ref char_string(uint16_t c, uint32_t n = 1) {
            if (signed_bits(n) < 0) { raise(E_ArgumentOutOfRangeException); return nullptr; }
            Ref s = new_string(n);
            if (s) for (uint32_t i = 0; i < n; ++i) store<uint16_t>(data(s) + i * 2, c);
            return s;
        }
        static Ref substring(Ref s, uint32_t start, uint32_t count) {
            if (!s) { raise(E_NullReferenceException); return nullptr; }
            if (start > s->length || count > s->length - start) {
                raise(E_ArgumentOutOfRangeException); return nullptr;
            }
            if (count == s->length) return s;
            Ref copy = new_string(count);
            if (copy) std::memcpy(data(copy), data(s) + start * 2, count * 2);
            return copy;
        }
        static bool string_equal(Ref a, Ref b) {
            if (a == b) return true;
            return a && b && a->length == b->length && std::memcmp(data(a), data(b), a->length * 2) == 0;
        }
        static Ref concat(Ref a, Ref b, Ref c = nullptr, Ref d = nullptr) {
            Ref inputs[] = {a, b, c, d};
            uint64_t n = 0;
            for (Ref s : inputs) if (s) n += s->length;
            if (n > INT32_MAX) { error = &out_of_memory; return nullptr; }
            Ref r = new_string(size_t(n));
            if (r) {
                byte* p = data(r);
                for (Ref s : inputs) if (s) {
                    std::memcpy(p, data(s), s->length * 2);
                    p += s->length * 2;
                }
            }
            return r;
        }
        static void write_codepoint(uint32_t c) {
            if (c >= 0xd800 && c <= 0xdfff) c = 0xfffd;
            if (c < 0x80) { std::putchar(int(c)); return; }
            if (c < 0x800) std::putchar(int(0xc0 | c >> 6));
            else {
                if (c < 0x10000) std::putchar(int(0xe0 | c >> 12));
                else {
                    std::putchar(int(0xf0 | c >> 18));
                    std::putchar(int(0x80 | ((c >> 12) & 63)));
                }
                std::putchar(int(0x80 | ((c >> 6) & 63)));
            }
            std::putchar(int(0x80 | (c & 63)));
        }
        static void write_string(Ref s) {
            if (!s) return;
            for (uint32_t i = 0; i < s->length; ++i) {
                uint32_t c = char_at(s, i);
                if (c >= 0xd800 && c <= 0xdbff && i + 1 < s->length) {
                    uint32_t next = char_at(s, i + 1);
                    if (next >= 0xdc00 && next <= 0xdfff) {
                        c = 0x10000 + ((c - 0xd800) << 10) + next - 0xdc00;
                        ++i;
                    }
                }
                write_codepoint(c);
            }
        }
        """;
}
