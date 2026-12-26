namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopTrace = """
        extern const char* const method_names[];
        #if defined(WINDAOT_DIAGNOSTICS)
        extern std::atomic<uint64_t> method_hits[];
        extern bool profile_enabled;
        extern bool method_watch[];
        #endif
        struct CallFrame;
        WA_STATE thread_local CallFrame* call_stack WA_INIT(nullptr);
        WA_STATE thread_local Ref last_failure WA_INIT(nullptr);
        // Keep thread-local storage trivial. Some MinGW threading runtimes free
        // emulated TLS before invoking C++ destructors on Win32 worker exit.
        // The outer ManagedExecution owns the optional diagnostic buffer.
        WA_STATE thread_local std::string* failure_stack WA_INIT(nullptr);
        struct CallFrame {
            CallFrame* previous;
            const char* method;
            uint32_t offset;
            explicit CallFrame(uint32_t id) : previous(call_stack), method(method_names[id]), offset(0) {
                call_stack = this;
            #if defined(WINDAOT_DIAGNOSTICS)
                if (profile_enabled) {
                    method_hits[id].fetch_add(1, std::memory_order_relaxed);
                    if (method_watch[id]) {
                        std::fprintf(stderr, "[WindAOT-live] %u\n", unsigned(id));
                        std::fflush(stderr);
                    }
                }
            #endif
            }
            ~CallFrame() { call_stack = previous; }
        };
        static std::string stack_text() {
            std::string text;
            for (auto it = call_stack; it; it = it->previous) {
                if (!text.empty()) text += "\r\n";
                text += "   at "; text += it->method;
                if (it->offset) {
                    char location[40];
                    std::snprintf(location, sizeof(location), " IL_%04x", it->offset);
                    text += location;
                }
            }
            return text;
        }
        static void remember_failure() {
            if (error && error != last_failure) {
                last_failure = error;
                if (!failure_stack) failure_stack = new std::string();
                *failure_stack = stack_text();
            }
        }
        static void print_failure() {
            if (error && error != &out_of_memory && error->bytes >= sizeof(Ref)) {
                Ref message = load<Ref>(data(error));
                if (message && message->type == string_type) std::fprintf(stderr, "%s\n", narrow(message).c_str());
            }
            if (failure_stack && !failure_stack->empty()) std::fprintf(stderr, "%s\n", failure_stack->c_str());
        }
        #if defined(WINDAOT_DIAGNOSTICS)
        static LONG WINAPI report_native_failure(EXCEPTION_POINTERS* x) {
            std::fprintf(stderr, "Native exception 0x%08lx at %p\n", x->ExceptionRecord->ExceptionCode, x->ExceptionRecord->ExceptionAddress);
            for (auto it = call_stack; it; it = it->previous)
                std::fprintf(stderr, "   at %s IL_%04x\n", it->method, it->offset);
            std::fflush(stderr);
            return EXCEPTION_EXECUTE_HANDLER;
        }
        #endif
        """;
}
