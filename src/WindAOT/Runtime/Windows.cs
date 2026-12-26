namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string WindowsHeaders = """
        #pragma once
        #if !defined(_WIN32)
        #error "WindAOT --platform windows needs a Windows SDK"
        #endif
        #ifndef NOMINMAX
        #define NOMINMAX
        #endif
        #define WA_WINDOWS 1
        #define WIN32_LEAN_AND_MEAN
        #include <windows.h>
        #include <objbase.h>
        #include <shlwapi.h>
        #include <shellapi.h>
        #include <urlmon.h>
        #include <winhttp.h>
        #include <bcrypt.h>
        #include <xmllite.h>
        #include <string>
        #include <vector>
        #include <algorithm>
        #include <memory>
        #include <mutex>
        #include <unordered_map>
        #include <cwctype>
        #include <cwchar>
        #include <regex>
        """;

    internal const string Windows = """
        static_assert(sizeof(wchar_t) == 2, "The Windows ABI uses UTF-16.");
        WA_STATE thread_local uint32_t last_win_error WA_INIT(0);
        static const wchar_t* wptr(Ref r) { return r ? reinterpret_cast<const wchar_t*>(data(r)) : nullptr; }
        static std::wstring wide(Ref r) { return r ? std::wstring(wptr(r), r->length) : std::wstring(); }
        static Ref from_wide(const wchar_t* p, size_t len) {
            if (!p) return nullptr;
            Ref s = new_string(len);
            if (s && len != 0) std::memcpy(data(s), p, len * 2);
            return s;
        }
        static Ref from_wide(const wchar_t* p) { return p ? from_wide(p, std::wcslen(p)) : nullptr; }
        static Ref from_wide(const std::wstring& s) { return from_wide(s.c_str(), s.size()); }
        static std::string narrow(Ref r, UINT cp = CP_UTF8) {
            if (!r || !r->length) return {};
            int n = WideCharToMultiByte(cp, 0, wptr(r), int(r->length), nullptr, 0, nullptr, nullptr);
            std::string out(n, '\0');
            if (n) WideCharToMultiByte(cp, 0, wptr(r), int(r->length), &out[0], n, nullptr, nullptr);
            return out;
        }
        static uintptr_t win_import(const char* module, const char* name, char suffix, uint32_t no_module, uint32_t no_export) {
            HMODULE lib = LoadLibraryExA(module, nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32 | LOAD_LIBRARY_SEARCH_APPLICATION_DIR);
            if (!lib) { raise(no_module); return 0; }
            FARPROC sym = suffix == 'W' ? GetProcAddress(lib, (std::string(name) + "W").c_str()) : nullptr;
            if (!sym) sym = GetProcAddress(lib, name);
            if (!sym && suffix == 'A') sym = GetProcAddress(lib, (std::string(name) + "A").c_str());
            if (!sym) raise(no_export);
            return reinterpret_cast<uintptr_t>(sym);
        }
        static void init_safe(Ref, uintptr_t, bool);
        static Ref safe_handle(uint32_t type, uintptr_t value, bool owned) {
            Ref r = allocate(type, 2 * sizeof(uintptr_t));
            if (r) init_safe(r, value, owned);
            return r;
        }
        static uintptr_t safe_value(Ref r) { return r ? load<uintptr_t>(data(r)) : 0; }

        struct CallbackSlot {
            Ref object;
            uintptr_t function;
        };
        WA_STATE std::vector<CallbackSlot*> callbacks;
        static uintptr_t bind_callback(Ref obj, CallbackSlot* slots, size_t count) {
            if (!obj) return 0;
            for (size_t i = 0; i < count; ++i) {
                if (slots[i].object == obj) return slots[i].function;
                if (!slots[i].object) {
                    slots[i].object = obj;
                    callbacks.push_back(slots + i);
                    return slots[i].function;
                }
            }
            raise(E_OutOfMemoryException);
            return 0;
        }
        static void trace_windows() {
            for (auto slot : callbacks) mark(slot->object);
        }
        """;
}
