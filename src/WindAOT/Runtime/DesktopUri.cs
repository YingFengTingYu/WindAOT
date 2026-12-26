namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopUri = """
        struct UriInfo : Resource {
            Text original, scheme, host, absolute, fragment, target, path, query;
            DWORD port;
            UriInfo() : port(0) {}
            bool parse(Ref input, uint32_t kind) {
                if (!input || kind > 2) return false;
                original = trim_wide(wide(input));
                if (original.find(L'\0') != Text::npos) return false;
                Text value = original;
                Text prefix = map_case(value.substr(0, value.find(':')), true);
                const bool ws = prefix == L"ws" || prefix == L"wss";
                if (ws) value.replace(0, prefix.size(), prefix == L"ws" ? L"http" : L"https");
                ComOwner<IUri> uri;
                DWORD flags = Uri_CREATE_CANONICALIZE | Uri_CREATE_NO_IE_SETTINGS;
                if (kind != 1) flags |= Uri_CREATE_ALLOW_RELATIVE;
                if (FAILED(CreateUri(value.c_str(), flags, 0, &uri.value))) return false;
                auto read = [&](Uri_PROPERTY property) {
                    BSTR text = nullptr;
                    Text result;
                    if (SUCCEEDED(uri->GetPropertyBSTR(property, &text, 0)) && text) result.assign(text, SysStringLen(text));
                    SysFreeString(text);
                    return result;
                };
                scheme = read(Uri_PROPERTY_SCHEME_NAME);
                if ((kind == 1 && scheme.empty()) || (kind == 2 && !scheme.empty())) return false;
                absolute = read(Uri_PROPERTY_ABSOLUTE_URI);
                host = read(Uri_PROPERTY_HOST);
                fragment = read(Uri_PROPERTY_FRAGMENT);
                target = read(Uri_PROPERTY_PATH_AND_QUERY);
                path = read(Uri_PROPERTY_PATH);
                query = read(Uri_PROPERTY_QUERY);
                uri->GetPort(&port);
                if (ws) { absolute.replace(0, scheme.size(), prefix); scheme = prefix; }
                return true;
            }
        };
        static Ref uri_text(Ref r) {
            const auto* uri = resource<UriInfo>(r);
            if (!uri) { raise(E_InvalidOperationException); return nullptr; }
            if (uri->scheme.empty()) return from_wide(uri->original);
            // Display spaces and UTF-8 text, leaving escaped delimiters intact.
            const Text& s = uri->absolute;
            Text text;
            auto octet = [&](size_t k) -> int {
                if (k + 2 >= s.size() || s[k] != '%') return -1;
                const int a = hex_digit(s[k+1]), b = hex_digit(s[k+2]);
                return a < 0 || b < 0 ? -1 : 16 * a + b;
            };
            for (size_t i = 0; i < s.size();) {
                int first = octet(i);
                if (first == 32) { text += L' '; i += 3; continue; }
                if (first >= 194 && first <= 244) {
                    const int size = first < 224 ? 2 : first < 240 ? 3 : 4;
                    char bytes[4] = {char(first)};
                    for (int j = 1; j < size; ++j) bytes[j] = char(octet(i + 3 * j));
                    wchar_t pair[2];
                    int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, bytes, size, pair, 2);
                    if (n) { text.append(pair, n); i += 3 * size; continue; }
                }
                text += s[i++];
            }
            return from_wide(text);
        }
        static Ref uri_parse(uint32_t type, Ref input, uint32_t kind, byte* output, uint32_t failure) {
            std::unique_ptr<UriInfo> address(new UriInfo());
            if (!address->parse(input, kind)) {
                if (output) store<Ref>(output, nullptr);
                if (failure) raise(input ? failure : E_ArgumentNullException);
                return nullptr;
            }
            Ref r = allocate(type, 0);
            if (r) set_resource(r, address.release());
            if (output) store(output, r);
            return r;
        }
        static Ref uri_escape(Ref source, bool escape) {
            if (!source) { raise(E_ArgumentNullException); return nullptr; }
            std::string value = narrow(source), result;
            const char* digits = "0123456789ABCDEF";
            for (size_t i = 0; i < value.size(); ++i) {
                unsigned char c = static_cast<unsigned char>(value[i]);
                if (escape && !digit_ascii(c) && !letter_ascii(c) && c != '-' && c != '_' && c != '.' && c != '~') {
                    result += '%'; result += digits[c >> 4]; result += digits[c & 15];
                } else if (!escape && c == '%' && i+2 < value.size() && hex_digit(value[i+1]) >= 0 && hex_digit(value[i+2]) >= 0) {
                    result += char((hex_digit(value[i+1]) << 4) | hex_digit(value[i+2])); i += 2;
                } else result += char(c);
            }
            return decode_string(reinterpret_cast<const byte*>(result.data()), uint32_t(result.size()), CP_UTF8);
        }
        """;
}
