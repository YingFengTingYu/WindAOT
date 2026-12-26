namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopPlatform = """
        // Cache the process-wide value across translation units. Managed calls
        // hold the heap gate, including the first call on a background thread.
        WA_STATE uint32_t processor_count_cache WA_INIT(0u);
        static uint32_t processor_count() {
            if (processor_count_cache) return processor_count_cache;
            DWORD_PTR affinity, system;
            DWORD active = GetActiveProcessorCount(ALL_PROCESSOR_GROUPS);
            DWORD count = active;
            if (GetProcessAffinityMask(GetCurrentProcess(), &affinity, &system) && affinity && (!active || affinity != system)) {
                count = 0;
                for (; affinity; affinity &= affinity - 1) ++count;
            }
            JOBOBJECT_CPU_RATE_CONTROL_INFORMATION limit = {};
            if (active && QueryInformationJobObject(nullptr, JobObjectCpuRateControlInformation, &limit, sizeof(limit), nullptr) &&
                    (limit.ControlFlags & JOB_OBJECT_CPU_RATE_CONTROL_ENABLE)) {
                DWORD rate = (limit.ControlFlags & JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP) ? limit.CpuRate :
                    (limit.ControlFlags & JOB_OBJECT_CPU_RATE_CONTROL_MIN_MAX_RATE) ? limit.MaxRate : 0u;
                if (rate) count = std::min(count, (active * rate + 9999u) / 10000u);
            }
            processor_count_cache = count ? count : 1u;
            return processor_count_cache;
        }
        static Ref process_args(uint32_t type) {
            int count;
            LPWSTR* args = CommandLineToArgvW(GetCommandLineW(), &count);
            if (!args) { io_failure(GetLastError()); return nullptr; }
            Ref result = new_array(type, count, sizeof(Ref));
            Root roots[] = {{&result, false}};
            Frame frame(roots);
            if (result) for (int i = 0; i < count && !error; ++i)
                store(data(result)+i*sizeof(Ref), from_wide(args[i]));
            LocalFree(args);
            return result;
        }
        struct ProcessData : Resource {
            DWORD pid;
            HANDLE handle;
            ProcessData(DWORD id, HANDLE h) : pid(id), handle(h) {}
            ~ProcessData() { if (handle) CloseHandle(handle); }
        };
        static Ref process_object(uint32_t type, DWORD id, HANDLE handle) {
            Ref r = allocate(type, 0);
            set_resource(r, new ProcessData(id, handle));
            return r;
        }
        struct WindowQuery { DWORD id; HWND window; };
        static BOOL CALLBACK process_window_visitor(HWND window, LPARAM parameter) {
            auto q = reinterpret_cast<WindowQuery*>(parameter);
            DWORD pid;
            GetWindowThreadProcessId(window, &pid);
            if (pid != q->id || !IsWindowVisible(window) || GetWindow(window, GW_OWNER)) return TRUE;
            q->window = window;
            return FALSE;
        }
        static uintptr_t process_window(Ref process) {
            WindowQuery q = {resource<ProcessData>(process)->pid, nullptr};
            EnumWindows(process_window_visitor, reinterpret_cast<LPARAM>(&q));
            return reinterpret_cast<uintptr_t>(q.window);
        }
        struct StartData : Resource {
            Text path;
            bool shell;
            explicit StartData(Ref arg) : path(wide(arg)), shell(false) {}
        };
        static Ref launch_info(uint32_t type, Ref name) {
            Ref r = allocate(type, 0);
            set_resource(r, new StartData(name));
            return r;
        }
        static Ref launch_process(uint32_t type, Ref info) {
            auto p = resource<StartData>(info);
            if (p->shell) {
                SHELLEXECUTEINFOW exec = {};
                exec.cbSize = sizeof(exec); exec.lpFile = p->path.c_str(); exec.nShow = SW_SHOWNORMAL;
                exec.fMask = SEE_MASK_NOCLOSEPROCESS | SEE_MASK_FLAG_NO_UI;
                if (!ShellExecuteExW(&exec)) { io_failure(GetLastError()); return nullptr; }
                return exec.hProcess ? process_object(type, GetProcessId(exec.hProcess), exec.hProcess) : nullptr;
            }
            STARTUPINFOW start = {};
            PROCESS_INFORMATION process = {};
            start.cb = sizeof(start);
            if (!CreateProcessW(p->path.c_str(), nullptr, nullptr, nullptr, FALSE, 0, nullptr, nullptr, &start, &process)) {
                io_failure(GetLastError()); return nullptr;
            }
            CloseHandle(process.hThread);
            return process_object(type, process.dwProcessId, process.hProcess);
        }
        struct RegistryHandle : Resource {
            HKEY key;
            explicit RegistryHandle(HKEY value) : key(value) {}
            void close() { if (key) RegCloseKey(key); key = nullptr; }
            ~RegistryHandle() { close(); }
        };
        static HKEY registry_root(Ref object) {
            switch (object->length) {
                case 1: return HKEY_CLASSES_ROOT;
                case 2: return HKEY_CURRENT_USER;
                case 3: return HKEY_LOCAL_MACHINE;
                default: return resource<RegistryHandle>(object)->key;
            }
        }
        static Ref registry_open(Ref parent, Ref name, bool create, bool writable) {
            HKEY key = nullptr;
            LSTATUS status = create ? RegCreateKeyExW(registry_root(parent), wptr(name), 0, nullptr, 0,
                KEY_READ | KEY_WRITE, nullptr, &key, nullptr) :
                RegOpenKeyExW(registry_root(parent), wptr(name), 0, writable ? KEY_READ|KEY_WRITE : KEY_READ, &key);
            if (status == ERROR_FILE_NOT_FOUND || status == ERROR_PATH_NOT_FOUND) return nullptr;
            if (status != ERROR_SUCCESS) { io_failure(status); return nullptr; }
            Ref r = allocate(parent->type, 0);
            set_resource(r, new RegistryHandle(key));
            return r;
        }
        static void registry_close(Ref object) {
            if (!object->length) resource<RegistryHandle>(object)->close();
        }
        static Ref registry_get(HKEY key, const wchar_t* subkey, Ref name, Ref fallback, uint32_t int_type, uint32_t long_type, uint32_t bytes_type) {
            DWORD kind = 0, size = 0;
            LSTATUS status = RegGetValueW(key, subkey, wptr(name), RRF_RT_ANY, &kind, nullptr, &size);
            if (status != ERROR_SUCCESS) return fallback;
            std::vector<byte> bytes(size+2);
            status = RegGetValueW(key, subkey, wptr(name), RRF_RT_ANY, &kind, bytes.data(), &size);
            if (status != ERROR_SUCCESS) return fallback;
            if (kind == REG_SZ || kind == REG_EXPAND_SZ) return from_wide(reinterpret_cast<wchar_t*>(bytes.data()));
            if (kind == REG_BINARY) return raw_bytes(bytes.data(), size, bytes_type);
            if (kind == REG_DWORD || kind == REG_QWORD) {
                Ref box = allocate(kind == REG_DWORD ? int_type : long_type, size);
                if (box) std::memcpy(data(box), bytes.data(), size);
                return box;
            }
            return fallback;
        }
        static Ref registry_value(Ref path, Ref name, Ref fallback, uint32_t int_type, uint32_t long_type, uint32_t bytes_type) {
            Text s = wide(path);
            size_t cut = s.find(L'\\');
            Text root = map_case(s.substr(0, cut), false);
            HKEY key = root == L"HKEY_CURRENT_USER" ? HKEY_CURRENT_USER :
                root == L"HKEY_LOCAL_MACHINE" ? HKEY_LOCAL_MACHINE :
                root == L"HKEY_CLASSES_ROOT" ? HKEY_CLASSES_ROOT : nullptr;
            if (!key) { raise(E_ArgumentException); return nullptr; }
            return registry_get(key, cut == Text::npos ? nullptr : s.c_str()+cut+1, name, fallback, int_type, long_type, bytes_type);
        }
        static void registry_set(Ref parent, Ref name, Ref value, uint32_t int_type, uint32_t bytes_type) {
            if (!value) { raise(E_ArgumentNullException); return; }
            DWORD kind = value->type == int_type ? REG_DWORD : value->type == string_type ? REG_SZ :
                         value->type == bytes_type ? REG_BINARY : REG_NONE;
            if (kind == REG_NONE) { raise(E_ArgumentException); return; }
            DWORD size = kind == REG_SZ ? (value->length+1)*2u : DWORD(value->bytes);
            auto status = RegSetValueExW(registry_root(parent), wptr(name), 0, kind, data(value), size);
            if (status != ERROR_SUCCESS) io_failure(status);
        }
        static Ref registry_names(Ref r, uint32_t type) {
            HKEY key = registry_root(r);
            std::vector<Text> names;
            for (;;) {
                wchar_t name[256]; DWORD size = 256;
                auto status = RegEnumKeyExW(key, DWORD(names.size()), name, &size, nullptr, nullptr, nullptr, nullptr);
                if (status == ERROR_NO_MORE_ITEMS) break;
                if (status != ERROR_SUCCESS) { io_failure(status); return nullptr; }
                names.emplace_back(name, size);
            }
            Ref values = new_array(type, names.size(), sizeof(Ref));
            Root roots[] = {{&values, false}};
            Frame frame(roots);
            if (values) for (size_t i = 0; i < names.size() && !error; ++i)
                store(data(values)+i*sizeof(Ref), from_wide(names[i]));
            return values;
        }
        static void span_change_case(const byte* source, const byte* target, bool lower) {
            Text mapped = map_case(wide_span(source), lower);
            if (mapped.size() > span_length(target)) { raise(E_ArgumentException); return; }
            if (!mapped.empty()) std::memcpy(span_ptr(target), mapped.data(), 2*mapped.size());
        }
        static uint32_t upper_scalar(uint32_t scalar) {
            if (scalar < 65536) return folded(uint16_t(scalar));
            uint32_t n = scalar - 0x10000;
            wchar_t pair[] = {wchar_t(0xd800 + (n >> 10)), wchar_t(0xdc00 + (n & 1023))};
            Text upper = map_case(Text(pair, 2), false);
            return upper.size() == 2 ? 0x10000u + ((upper[0]-0xd800u)<<10) + upper[1] - 0xdc00u : scalar;
        }
        """;
}
