namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopText = """
        using Text = std::wstring;
        static Text wide_span(const byte* s) {
            if (!span_length(s)) return {};
            return Text(reinterpret_cast<const wchar_t*>(span_ptr(s)), span_length(s));
        }
        static Text wide_part(Ref s, uint32_t start, uint32_t length) {
            if (!s || start > s->length || length > s->length - start) { raise(E_ArgumentOutOfRangeException); return {}; }
            return Text(reinterpret_cast<const wchar_t*>(data(s)) + start, length);
        }
        static bool is_space(uint32_t x) {
            return (x >= 9 && x <= 13) || x == 32 || x == 0x85 || x == 0xa0 || x == 0x1680 ||
                   (x >= 0x2000 && x <= 0x200a) || x == 0x2028 || x == 0x2029 || x == 0x202f ||
                   x == 0x205f || x == 0x3000;
        }
        static bool is_blank(Ref s) {
            if (s) for (uint32_t i = 0; i < s->length; ++i) if (!is_space(char_at(s, i))) return false;
            return true;
        }
        static Text map_case(const Text& s, bool lower) {
            if (s.empty()) return {};
            DWORD mode = lower ? LCMAP_LOWERCASE : LCMAP_UPPERCASE;
            int n = LCMapStringEx(LOCALE_NAME_INVARIANT, mode, s.data(), int(s.size()), nullptr, 0, nullptr, nullptr, 0);
            Text result(n, 0);
            if (n > 0) LCMapStringEx(LOCALE_NAME_INVARIANT, mode, s.data(), int(s.size()), &result[0], n, nullptr, nullptr, 0);
            return result;
        }
        static Text trim_wide(const Text& s, const Text& chars = Text(), int sides = 3) {
            size_t i = 0, j = s.size();
            auto match = [&](wchar_t ch) { return chars.empty() ? is_space(ch) : chars.find(ch) != Text::npos; };
            if (sides & 1) while (i < j && match(s[i])) ++i;
            if (sides & 2) while (i < j && match(s[j-1])) --j;
            return s.substr(i, j-i);
        }
        static void trim_span(byte* result, const byte* span, int sides) {
            byte* p = span_ptr(span);
            uint32_t i = 0, j = span_length(span);
            if (sides & 1) while (i < j && is_space(load<uint16_t>(p + i*2u))) ++i;
            if (sides & 2) while (i < j && is_space(load<uint16_t>(p + (j-1)*2u))) --j;
            init_span(result, i ? p + i * 2u : p, j-i);
        }
        static int32_t text_index(const Text& s, const Text& needle, uint32_t start, uint32_t count, uint32_t comparison, int mode) {
            if (start > s.size() || (count != UINT32_MAX && count > s.size() - start)) { raise(E_ArgumentOutOfRangeException); return -1; }
            Text part = s.substr(start, count);
            Text query = needle;
            if (comparison & 1) { part = map_case(part, false); query = map_case(query, false); }
            size_t pos = (mode == 1 || mode == 3) ? part.rfind(query) : part.find(query);
            if (mode == 2) return pos == 0;
            if (mode == 3) return pos != Text::npos && pos + query.size() == part.size();
            if (mode == 4) return pos != Text::npos;
            if (mode == 5) return part == query;
            return pos == Text::npos ? -1 : int32_t(start + pos);
        }
        static int32_t compare_part(Ref a, uint32_t i, Ref b, uint32_t j, uint32_t count, uint32_t mode) {
            if (!a || !b) return compare_text(a, b, (mode & 1) != 0);
            if (i > a->length || j > b->length || count > INT32_MAX) { raise(E_ArgumentOutOfRangeException); return 0; }
            Text left = wide(a).substr(i, count), right = wide(b).substr(j, count);
            if (mode & 1) { left = map_case(left, false); right = map_case(right, false); }
            return left.compare(right);
        }
        static Ref replaced(Ref s, const Text& old, const Text& value, bool ignore_case) {
            if (old.empty()) { raise(E_ArgumentException); return nullptr; }
            Text text = wide(s), match = ignore_case ? map_case(text, false) : text, result;
            Text pattern = ignore_case ? map_case(old, false) : old;
            size_t at = 0, i;
            while ((i = match.find(pattern, at)) != Text::npos) {
                result.append(text, at, i-at);
                result += value;
                at = i + pattern.length();
            }
            if (!at) return s;
            result.append(text, at, text.size() - at);
            return from_wide(result);
        }
        static Ref split_text(Ref s, const Text& separators, uint32_t limit, uint32_t options, uint32_t type) {
            if (limit > INT32_MAX) { raise(E_ArgumentOutOfRangeException); return nullptr; }
            Text text = wide(s);
            std::vector<Text> parts;
            if (limit != 0) {
                size_t start = 0;
                for (size_t i = 0; i <= text.size(); ++i) {
                    if (i < text.size() && !(separators.empty() ? is_space(text[i]) : separators.find(text[i]) != Text::npos)) continue;
                    Text part = text.substr(start, i - start);
                    if (options & 2) part = trim_wide(part);
                    if (!(options & 1) || !part.empty()) {
                        if (parts.size() + 1 == limit) {
                            part = text.substr(start);
                            parts.push_back((options & 2) ? trim_wide(part) : part);
                            break;
                        }
                        parts.push_back(part);
                    }
                    start = i + 1;
                }
            }
            Ref result = new_array(type, parts.size(), sizeof(Ref));
            const Root roots[] = {{&result, false}};
            Frame root(roots);
            for (size_t i = 0; i < parts.size() && !error; ++i)
                store<Ref>(data(result) + i * sizeof(Ref), from_wide(parts[i]));
            return result;
        }
        static Ref join_strings(const Text& sep, const byte* ptr, uint32_t start, uint32_t count, uint32_t len) {
            if (start > len || count > len - start) { raise(E_ArgumentOutOfRangeException); return nullptr; }
            Text result;
            for (uint32_t i = 0; i < count; ++i) {
                if (i) result.append(sep);
                result += wide(load<Ref>(ptr + (start + i) * sizeof(Ref)));
            }
            return from_wide(result);
        }
        static Ref builder_new(uint32_t type, uint32_t capacity) {
            if (capacity > INT32_MAX) { raise(E_ArgumentOutOfRangeException); return nullptr; }
            Ref b = allocate(type, 2 * sizeof(Ref));
            if (b) store<uint32_t>(data(b) + sizeof(Ref), capacity ? capacity : 16);
            return b;
        }
        static Ref builder_text(Ref b) {
            Ref s = load<Ref>(data(b));
            if (!s) { s = new_string(0); store<Ref>(data(b), s); }
            return s;
        }
        static Ref builder_append(Ref b, const Text& more) {
            Text value = wide(load<Ref>(data(b))) + more;
            store<Ref>(data(b), from_wide(value));
            if (load<uint32_t>(data(b) + sizeof(Ref)) < value.size()) store<uint32_t>(data(b) + sizeof(Ref), uint32_t(value.size()));
            return b;
        }
        static Ref builder_clear(Ref b) { store<Ref>(data(b), nullptr); return b; }
        static bool digit_ascii(uint32_t ch) { return ch >= 48u && ch <= 57u; }
        static bool letter_ascii(uint32_t ch) { ch |= 32u; return ch >= 97u && ch <= 122u; }
        static int hex_digit(uint32_t ch) {
            if (digit_ascii(ch)) return int(ch) - 48;
            ch |= 32u;
            return ch >= 97u && ch <= 102u ? int(ch) - 87 : -1;
        }
        static Ref codepoint_string(uint32_t scalar) {
            if (scalar > 0x10ffff || (scalar >= 0xd800 && scalar < 0xe000)) { raise(E_ArgumentOutOfRangeException); return nullptr; }
            if (scalar < 65536) return char_string(uint16_t(scalar));
            scalar -= 0x10000;
            wchar_t units[2] = {wchar_t(0xd800 | (scalar >> 10)), wchar_t(0xdc00 | (scalar & 0x3ff))};
            return from_wide(units, 2);
        }
        static uint32_t unicode_kind(uint32_t scalar) {
            wchar_t units[2] = {wchar_t(scalar), 0};
            WORD info[2] = {};
            if (scalar >= 65536) {
                scalar -= 65536;
                units[0] = wchar_t(0xd800 + (scalar >> 10));
                units[1] = wchar_t(0xdc00 + (scalar & 1023));
            }
            GetStringTypeW(CT_CTYPE1, units, units[1] ? 2 : 1, info);
            WORD bits = info[0];
            if (bits & C1_UPPER) return 0;
            if (bits & C1_LOWER) return 1;
            if (bits & C1_ALPHA) return 4;
            if (bits & C1_DIGIT) return 8;
            if (bits & C1_CNTRL) return 14;
            if (bits & C1_SPACE) return 11;
            if (bits & C1_PUNCT) return 24;
            return 29;
        }
        static Ref hex_text(const byte* p, uint32_t size, bool lower) {
            const wchar_t* digits = lower ? L"0123456789abcdef" : L"0123456789ABCDEF";
            Text t(size_t(size) * 2, 0);
            for (uint32_t i = 0; i < size; ++i) { t[i*2] = digits[p[i] >> 4]; t[i*2+1] = digits[p[i] & 15]; }
            return from_wide(t);
        }
        static Ref raw_bytes(const void* p, size_t length, uint32_t type) {
            Ref r = new_array(type, length, 1);
            if (r && length) std::memcpy(data(r), p, length);
            return r;
        }
        static Ref decode_unicode(const byte* p, uint32_t count, uint32_t cp, bool strict) {
            const uint32_t width = cp >= 12000 ? 4 : 2;
            const bool big = (cp & 1u) != 0;
            Text text;
            text.reserve(count / 2);
            auto unit = [&](uint32_t i) {
                uint32_t n = 0;
                for (uint32_t j = 0; j < width; ++j) n = (n << 8) | p[i + (big ? j : width - 1 - j)];
                return n;
            };
            uint32_t i = 0;
            while (i < count) {
                uint32_t ch = count - i >= width ? unit(i) : UINT32_MAX;
                i += std::min(width, count - i);
                if (width == 2 && ch >= 0xd800 && ch < 0xdc00 && count - i >= 2) {
                    uint32_t low = unit(i);
                    if (low >= 0xdc00 && low < 0xe000) {
                        text += wchar_t(ch);
                        text += wchar_t(low);
                        i += 2;
                        continue;
                    }
                }
                if (ch > 0x10ffff || (ch >= 0xd800 && ch < 0xe000)) {
                    if (strict) { raise(E_DecoderFallbackException); return nullptr; }
                    ch = 0xfffd;
                }
                if (ch > 0xffff) {
                    ch -= 0x10000;
                    text += wchar_t(0xd800 | (ch >> 10));
                    ch = 0xdc00 | (ch & 1023);
                }
                text += wchar_t(ch);
            }
            return from_wide(text);
        }
        static Ref encode_unicode(Ref r, uint32_t cp, bool strict, uint32_t type) {
            const uint32_t width = cp >= 12000 ? 4 : 2;
            const bool big = (cp & 1u) != 0;
            std::vector<byte> bytes;
            bytes.reserve(size_t(r->length) * width);
            auto put = [&](uint32_t n) {
                for (uint32_t j = 0; j < width; ++j)
                    bytes.push_back(byte(n >> (8 * (big ? width - 1 - j : j))));
            };
            for (uint32_t i = 0; i < r->length; ++i) {
                uint32_t ch = char_at(r, i);
                if (ch >= 0xd800 && ch < 0xe000) {
                    uint32_t low = i + 1 < r->length ? char_at(r, i+1) : 0;
                    if (ch < 0xdc00 && low >= 0xdc00 && low < 0xe000) {
                        ++i;
                        if (width == 2) { put(ch); put(low); continue; }
                        ch = 0x10000 + ((ch - 0xd800) << 10) + low - 0xdc00;
                    } else {
                        if (strict) { raise(E_EncoderFallbackException); return nullptr; }
                        ch = 0xfffd;
                    }
                }
                put(ch);
            }
            return raw_bytes(bytes.data(), bytes.size(), type);
        }
        // Win32 can merge an invalid lead/continuation pair into one replacement.
        // .NET replaces each maximal subpart, leaving the first offending byte
        // available as the start of the next scalar.
        static Ref repair_utf8(const byte* p, uint32_t count) {
            Text text;
            text.reserve(count);
            for (uint32_t i = 0; i < count;) {
                byte lead = p[i++];
                if (lead < 0x80) { text += wchar_t(lead); continue; }
                if (lead < 0xc2 || lead > 0xf4) { text += wchar_t(0xfffd); continue; }
                int extra = lead < 0xe0 ? 1 : lead < 0xf0 ? 2 : 3;
                uint32_t ch = lead & (63u >> extra);
                for (int k = 0; k < extra; ++k) {
                    if (i == count) { ch = 0xfffd; break; }
                    byte b = p[i];
                    if ((b & 0xc0) != 0x80 || (k == 0 &&
                        ((lead == 0xe0 && b < 0xa0) || (lead == 0xed && b > 0x9f) ||
                         (lead == 0xf0 && b < 0x90) || (lead == 0xf4 && b > 0x8f)))) {
                        ch = 0xfffd;
                        break;
                    }
                    ++i;
                    ch = (ch << 6) | (b & 63);
                }
                if (ch > 0xffff) {
                    ch -= 0x10000;
                    text += wchar_t(0xd800 | (ch >> 10));
                    ch = 0xdc00 | (ch & 1023);
                }
                text += wchar_t(ch);
            }
            return from_wide(text);
        }
        static Ref decode_string(const byte* p, uint32_t count, uint32_t cp) {
            if (!count) return new_string(0);
            bool strict = (cp & 0x80000000u) != 0;
            cp &= 0xffffu;
            if (cp == 1200 || cp == 1201 || cp == 12000 || cp == 12001) return decode_unicode(p, count, cp, strict);
            if (cp == 20127) {
                Text t(count, 0);
                for (uint32_t i = 0; i < count; ++i) t[i] = p[i] < 128 ? p[i] : '?';
                return from_wide(t);
            }
            auto chars = reinterpret_cast<const char*>(p);
            DWORD flags = strict || cp == CP_UTF8 ? MB_ERR_INVALID_CHARS : 0;
            int n = MultiByteToWideChar(cp, flags, chars, count, nullptr, 0);
            if (!n && !strict && cp == CP_UTF8) return repair_utf8(p, count);
            if (!n) { raise(E_DecoderFallbackException); return nullptr; }
            Text t(n, 0);
            MultiByteToWideChar(cp, flags, chars, count, &t[0], n);
            return from_wide(t);
        }
        static Ref encode_string(Ref r, uint32_t cp, uint32_t type) {
            if (!r) { raise(E_ArgumentNullException); return nullptr; }
            bool strict = (cp & 0x80000000u) != 0;
            cp &= 0xffffu;
            if (cp == 1200 || cp == 1201 || cp == 12000 || cp == 12001) return encode_unicode(r, cp, strict, type);
            if (cp == 20127) {
                std::string s(r->length, '?');
                for (uint32_t i = 0; i < r->length; ++i) if (char_at(r, i) < 128) s[i] = char(char_at(r, i));
                return raw_bytes(s.data(), s.size(), type);
            }
            if (!r->length) return new_array(type, 0, 1);
            DWORD flags = strict ? WC_ERR_INVALID_CHARS : 0;
            int n = WideCharToMultiByte(cp, flags, wptr(r), int(r->length), nullptr, 0, nullptr, nullptr);
            if (!n) { raise(E_EncoderFallbackException); return nullptr; }
            Ref bytes = new_array(type, n, 1);
            if (bytes) WideCharToMultiByte(cp, flags, wptr(r), int(r->length), reinterpret_cast<char*>(data(bytes)), n, nullptr, nullptr);
            return bytes;
        }
        static Ref unhex(Ref input, uint32_t type) {
            if (!input || (input->length & 1)) { raise(E_FormatException); return nullptr; }
            auto n = input->length / 2;
            Ref result = new_array(type, n, 1);
            if (result) for (uint32_t i = 0; i < n; ++i) {
                int hi = hex_digit(char_at(input, 2*i)), lo = hex_digit(char_at(input, 2*i+1));
                if (hi < 0 || lo < 0) { raise(E_FormatException); return nullptr; }
                data(result)[i] = byte(hi * 16 + lo);
            }
            return result;
        }
        static Ref unbase64(Ref input, uint32_t type) {
            if (!input) { raise(E_ArgumentNullException); return nullptr; }
            std::vector<byte> result;
            uint32_t bits = 0, n = 0, padding = 0, count = 0;
            for (wchar_t c : wide(input)) {
                if (is_space(c)) continue;
                ++count;
                if (c == '=') { ++padding; continue; }
                int k = (c >= 'A' && c <= 'Z') ? c - 'A' : (c >= 'a' && c <= 'z') ? c - 'a' + 26 :
                    digit_ascii(c) ? c - '0' + 52 : c == '+' ? 62 : c == '/' ? 63 : -1;
                if (k < 0 || padding) { raise(E_FormatException); return nullptr; }
                bits = (bits << 6) | uint32_t(k);
                n += 6;
                if (n >= 8) { n -= 8; result.push_back(byte(bits >> n)); }
            }
            if (count % 4 || padding > 2) { raise(E_FormatException); return nullptr; }
            return raw_bytes(result.data(), result.size(), type);
        }
        """;
}
