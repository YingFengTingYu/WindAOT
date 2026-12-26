namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopNative = """
        static uint64_t performance_ticks() {
            LARGE_INTEGER x;
            QueryPerformanceCounter(&x);
            return uint64_t(x.QuadPart);
        }
        static uint64_t performance_frequency() {
            LARGE_INTEGER x;
            QueryPerformanceFrequency(&x);
            return uint64_t(x.QuadPart);
        }
        static uint64_t utc_ticks() {
            FILETIME t;
            GetSystemTimePreciseAsFileTime(&t);
            return load<uint64_t>(&t) + 504911232000000000ull;
        }
        static bool guid_try(byte* dest, Ref str) {
            store(dest, GUID{});
            if (!str) return false;
            Text t = trim_wide(wide(str));
            if (t.size() == 32) {
                for (int n : {20, 16, 12, 8}) t.insert(n, L"-");
            }
            if (t.size() == 36) t = L"{" + t + L"}";
            if (t.size() == 38 && t.front() == L'(' && t.back() == L')') { t.front() = L'{'; t.back() = L'}'; }
            GUID id = {};
            if (t.size() != 38 || t.front() != '{' || FAILED(CLSIDFromString(t.c_str(), &id))) return false;
            store(dest, id);
            return true;
        }
        static void guid_read(byte* dest, Ref str) {
            if (!guid_try(dest, str)) raise(str ? E_FormatException : E_ArgumentNullException);
        }
        static void guid_exact(byte* dest, Ref str, Ref format) {
            Text s = trim_wide(wide(str));
            uint16_t mode = format && format->length == 1 ? folded(char_at(format,0)) : 0;
            if ((mode == 'D' && s.size() == 36) || (mode == 'N' && s.size() == 32) ||
                (mode == 'B' && s.size() == 38 && s.front() == '{') || (mode == 'P' && s.size() == 38 && s.front() == '('))
                guid_read(dest, str);
            else raise(E_FormatException);
        }
        static void guid_new(byte* dest) {
            GUID id = {};
            if (FAILED(CoCreateGuid(&id))) raise(E_InvalidOperationException);
            else store(dest, id);
        }
        static Ref guid_string(const byte* value, Ref spec) {
            wchar_t buffer[40];
            StringFromGUID2(load<GUID>(value), buffer, 40);
            Text t = map_case(buffer, true);
            uint16_t mode = spec && spec->length ? folded(char_at(spec, 0)) : 'D';
            if (spec && spec->length > 1) { raise(E_FormatException); return nullptr; }
            if (mode == 'P') { t.front() = '('; t.back() = ')'; }
            else if (mode == 'D' || mode == 'N') {
                t = t.substr(1, 36);
                if (mode == 'N') t.erase(std::remove(t.begin(), t.end(), '-'), t.end());
            } else if (mode != 'B') { raise(E_FormatException); return nullptr; }
            return from_wide(t);
        }
        static uintptr_t native_alloc(uintptr_t count, uintptr_t size, bool zero) {
            if (size && count > SIZE_MAX / size) { error = &out_of_memory; return 0; }
            size_t bytes = std::max<size_t>(count * size, 1);
            void* ptr = zero ? std::calloc(1, bytes) : std::malloc(bytes);
            if (!ptr) error = &out_of_memory;
            return reinterpret_cast<uintptr_t>(ptr);
        }
        static uintptr_t native_local(uintptr_t ptr, size_t size) {
            HLOCAL result = ptr ? LocalReAlloc(reinterpret_cast<HLOCAL>(ptr), size, LMEM_MOVEABLE)
                                : LocalAlloc(LMEM_FIXED, size);
            if (!result) error = &out_of_memory;
            return reinterpret_cast<uintptr_t>(result);
        }
        static uintptr_t native_utf8(Ref text) {
            if (!text) return 0;
            std::string value = narrow(text);
            void* dest = CoTaskMemAlloc(value.size()+1);
            if (dest) std::memcpy(dest, value.c_str(), value.size()+1);
            else error = &out_of_memory;
            return reinterpret_cast<uintptr_t>(dest);
        }
        static Ref native_string(uintptr_t ptr, UINT code_page, uint32_t length = UINT32_MAX) {
            if (!ptr) return nullptr;
            if (code_page == 1200u) {
                auto p = reinterpret_cast<const wchar_t*>(ptr);
                return length == UINT32_MAX ? from_wide(p) : from_wide(p, length);
            }
            if (length == UINT32_MAX) length = uint32_t(std::strlen(reinterpret_cast<const char*>(ptr)));
            return decode_string(reinterpret_cast<const byte*>(ptr), length, code_page);
        }
        static void native_copy(Ref arr, uint32_t start, uintptr_t ptr, uint32_t count, size_t stride, bool read) {
            if (!arr || !ptr) { raise(E_ArgumentNullException); return; }
            if (start > arr->length || count > arr->length - start) { raise(E_ArgumentOutOfRangeException); return; }
            byte* src = reinterpret_cast<byte*>(ptr);
            byte* dst = data(arr) + size_t(start) * stride;
            if (!read) std::swap(src, dst);
            std::memmove(dst, src, size_t(count) * stride);
        }
        static uintptr_t native_library(Ref path, byte* out, uint32_t fail) {
            if (!path) { raise(E_ArgumentNullException); return 0; }
            DWORD flags = LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32;
            if (full_path(wide(path))) flags |= LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR;
            uintptr_t value = reinterpret_cast<uintptr_t>(LoadLibraryExW(wptr(path), nullptr, flags));
            if (out) store(out, value);
            if (!value && fail) raise(fail);
            return value;
        }
        static uintptr_t native_symbol(uintptr_t module, Ref name, byte* out, uint32_t fail) {
            if (!module || !name) { raise(E_ArgumentNullException); return 0; }
            uintptr_t value = reinterpret_cast<uintptr_t>(GetProcAddress(reinterpret_cast<HMODULE>(module), narrow(name).c_str()));
            if (out) store(out, value);
            if (!value && fail) raise(fail);
            return value;
        }
        static Ref native_message(uint32_t code) {
            LPWSTR text = nullptr;
            DWORD len = FormatMessageW(FORMAT_MESSAGE_ALLOCATE_BUFFER | FORMAT_MESSAGE_FROM_SYSTEM |
                FORMAT_MESSAGE_IGNORE_INSERTS, nullptr, code, 0, reinterpret_cast<LPWSTR>(&text), 0, nullptr);
            Text message = len ? trim_wide(Text(text, len)) : std::to_wstring(code);
            LocalFree(text);
            return from_wide(message);
        }
        static Ref native_error(uint32_t type, uint32_t code, Ref message) {
            Ref r = allocate(type, 2*sizeof(Ref), code);
            if (!r) return nullptr;
            Root roots[] = {{&r, false}};
            Frame frame(roots);
            store(data(r), message ? message : native_message(code));
            return r;
        }
        static void check_hresult(uint32_t code, uint32_t type) {
            if (code & 0x80000000u) {
                Ref e = native_error(type, code, nullptr);
                if (e) error = e;
            }
        }
        """;
}
