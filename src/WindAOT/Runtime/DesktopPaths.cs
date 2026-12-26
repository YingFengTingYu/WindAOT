namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopPaths = """
        static Ref culture_name(uint32_t locale) {
            wchar_t buf[LOCALE_NAME_MAX_LENGTH] = {};
            int n = LCIDToLocaleName(locale, buf, LOCALE_NAME_MAX_LENGTH, 0);
            if (!n) { raise(E_ArgumentException); return nullptr; }
            return from_wide(buf, n-1);
        }
        static Ref culture_for(uint32_t type, Ref name) {
            LCID id = name ? LocaleNameToLCID(wptr(name), LOCALE_ALLOW_NEUTRAL_NAMES) : 0;
            if (!id) { raise(E_ArgumentException); return nullptr; }
            return allocate(type, 0, id);
        }
        static bool directory_sep(wchar_t ch) { return ch == L'\\' || ch == L'/'; }
        static bool drive_path(const Text& s) { return s.size() > 1 && letter_ascii(s[0]) && s[1] == L':'; }
        static bool full_path(const Text& s) {
            return (drive_path(s) && s.size() > 2 && directory_sep(s[2])) ||
                   (s.size() > 1 && directory_sep(s[0]) && directory_sep(s[1]));
        }
        static Text combine_text(const Text& x, const Text& y) {
            if (x.empty() || (!y.empty() && (directory_sep(y.front()) || drive_path(y)))) return y;
            if (y.empty()) return x;
            return directory_sep(x.back()) || x.back() == L':' ? x+y : x+L'\\'+y;
        }
        static bool device_path(const Text& s) {
            return s.size() >= 4 && directory_sep(s[0]) && directory_sep(s[3]) &&
                ((directory_sep(s[1]) && (s[2] == L'?' || s[2] == L'.')) || (s[1] == L'?' && s[2] == L'?'));
        }
        static size_t path_root(const Text& s) {
            if (drive_path(s)) return s.size() > 2 && directory_sep(s[2]) ? 3 : 2;
            if (s.empty() || !directory_sep(s.front())) return 0;
            size_t k = 2;
            if (device_path(s)) {
                if (s.size() >= 8 && directory_sep(s[7]) && CompareStringOrdinal(s.data()+4, 3, L"UNC", 3, TRUE) == CSTR_EQUAL)
                    k = 8;
                else {
                    k = 4;
                    while (k < s.size() && !directory_sep(s[k])) ++k;
                    return k > 4 && k < s.size() ? k+1 : k;
                }
            } else if (s.size() < 2 || !directory_sep(s[1])) return 1;
            for (int part = 0; part < 2; ++part) {
                if (part && k < s.size()) ++k;
                while (k < s.size() && !directory_sep(s[k])) ++k;
            }
            return k;
        }
        static Ref path_part(Ref value, int mode) {
            if (!value) return nullptr;
            Text s = wide(value);
            size_t k = s.find_last_of(L"\\/");
            size_t root = path_root(s);
            size_t first = std::max(root, k == Text::npos ? size_t(0) : k + 1);
            if (mode == 0) {
                if (s.size() <= root) return nullptr;
                while (first > root && directory_sep(s[first-1])) --first;
                s.resize(first);
                std::replace(s.begin(), s.end(), L'/', L'\\');
            } else if (mode == 4) {
                s.erase(0, first);
                size_t ext = s.find_last_of(L'.');
                if (ext != Text::npos) s.resize(ext);
            } else if (mode == 1) s.erase(0, first);
            else if (mode == 2) {
                size_t i = s.find_last_of(L'.');
                s.erase(0, i == Text::npos || i < first || i+1 == s.size() ? s.size() : i);
            } else if (mode == 3 && s.size() > root && directory_sep(s.back())) s.pop_back();
            return from_wide(s);
        }
        static Text absolute_path(Ref path, bool report = true) {
            if (!path) { if (report) raise(E_ArgumentNullException); return {}; }
            Text t = wide(path);
            if (t.find_first_not_of(L' ') == Text::npos || t.find(L'\0') != Text::npos) {
                if (report) raise(E_ArgumentException);
                return {};
            }
            if (t.compare(0, 4, L"\\\\?\\") == 0 || t.compare(0, 4, L"\\??\\") == 0) return t;
            DWORD size = GetFullPathNameW(t.c_str(), 0, nullptr, nullptr);
            std::vector<wchar_t> full(size);
            DWORD n = size ? GetFullPathNameW(t.c_str(), size, full.data(), nullptr) : 0;
            if (!n || n >= size) {
                if (report) raise(GetLastError() == ERROR_FILENAME_EXCED_RANGE ? E_PathTooLongException : E_IOException);
                return {};
            }
            return Text(full.data(), n);
        }
        static size_t after_separators(const Text& s, size_t i) {
            while (i < s.size() && directory_sep(s[i])) ++i;
            return i;
        }
        static size_t component_end(const Text& s, size_t i) {
            while (i < s.size() && !directory_sep(s[i])) ++i;
            return i;
        }
        static Ref relative_path(Ref from, Ref to) {
            if (!from || !to) { raise(E_ArgumentNullException); return nullptr; }
            Text base = absolute_path(from);
            if (error) return nullptr;
            Text target = absolute_path(to);
            if (error) return nullptr;
            size_t root = path_root(base);
            if (root != path_root(target) || CompareStringOrdinal(base.data(), int(root), target.data(), int(root), TRUE) != CSTR_EQUAL)
                return from_wide(target);

            // Match whole components to distinguish siblings such as "src" and "src2".
            size_t i = after_separators(base, root), j = after_separators(target, root);
            while (i < base.size() && j < target.size()) {
                size_t a = component_end(base, i), b = component_end(target, j);
                if (a-i != b-j || CompareStringOrdinal(base.data()+i, int(a-i), target.data()+j, int(b-j), TRUE) != CSTR_EQUAL) break;
                i = after_separators(base, a);
                j = after_separators(target, b);
            }
            Text result;
            while (i < base.size()) {
                if (!result.empty()) result += L'\\';
                result += L"..";
                i = after_separators(base, component_end(base, i));
            }
            if (j < target.size()) {
                if (!result.empty()) result += L'\\';
                result.append(target, j, Text::npos);
            }
            return result.empty() ? from_wide(L".") : from_wide(result);
        }
        static Text process_path(bool directory) {
            std::vector<wchar_t> buf(32768);
            DWORD len = GetModuleFileNameW(nullptr, buf.data(), DWORD(buf.size()));
            Text path(buf.data(), len);
            if (directory) path.resize(path.find_last_of(L"\\/") + 1);
            return path;
        }
        static Ref system_directory() {
            wchar_t buf[MAX_PATH+1] = {};
            UINT n = GetSystemDirectoryW(buf, MAX_PATH+1);
            return n <= MAX_PATH ? from_wide(buf, n) : nullptr;
        }
        static Ref environment_value(Ref name) {
            if (!name) { raise(E_ArgumentNullException); return nullptr; }
            DWORD n = GetEnvironmentVariableW(wptr(name), nullptr, 0);
            if (!n) return nullptr;
            std::vector<wchar_t> chars(n);
            DWORD size = GetEnvironmentVariableW(wptr(name), chars.data(), n);
            if (size >= n) return environment_value(name);
            return from_wide(chars.data(), size);
        }
        static bool check_os(uint32_t major, uint32_t minor, uint32_t build, uint32_t rev) {
            typedef LONG (WINAPI *GetVersionFn)(OSVERSIONINFOW*);
            GetVersionFn read_version = reinterpret_cast<GetVersionFn>(GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "RtlGetVersion"));
            OSVERSIONINFOW os = {};
            os.dwOSVersionInfoSize = sizeof(os);
            if (!read_version || read_version(&os)) return false;
            if (os.dwMajorVersion != major) return os.dwMajorVersion > major;
            if (os.dwMinorVersion != minor) return os.dwMinorVersion > minor;
            return os.dwBuildNumber > build || (os.dwBuildNumber == build && rev == 0);
        }
        static Ref temporary_directory() {
            std::vector<wchar_t> path(MAX_PATH + 1);
            DWORD n = GetTempPathW(DWORD(path.size()), path.data());
            if (n >= path.size()) {
                path.resize(size_t(n) + 1);
                n = GetTempPathW(DWORD(path.size()), path.data());
            }
            if (!n || n >= path.size()) { raise(E_IOException); return nullptr; }
            return from_wide(path.data(), n);
        }
        // An executable owns its streams. A library keeps the host's CRT mode.
        WA_STATE bool binary_stdout WA_INIT(false), binary_stderr WA_INIT(false);
        static void write_newline(FILE* out) {
            if (out == stdout ? binary_stdout : binary_stderr) std::fputc('\r', out);
            std::fputc('\n', out);
        }
        WA_STATE std::vector<byte> trace_outputs;
        static uint32_t add_console_listener(Ref listener) {
            trace_outputs.push_back(listener->length ? 1 : 0);
            return uint32_t(trace_outputs.size());
        }
        static void trace_message(Ref message) {
            OutputDebugStringW((wide(message) + L"\r\n").c_str());
            if (trace_outputs.empty()) return;
            std::string value = narrow(message);
            for (byte destination : trace_outputs) {
                FILE* out = destination ? stderr : stdout;
                std::fwrite(value.data(), 1, value.size(), out);
                write_newline(out);
            }
        }
        static void write_error(Ref text) {
            std::string value = narrow(text);
            std::fwrite(value.data(), 1, value.size(), stderr);
            write_newline(stderr);
        }
        """;
}
