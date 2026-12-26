namespace WindAOT;

internal static partial class RuntimeText
{
    // Used only by the translation unit containing main.
    internal const string WindowsExit = """
        static void wait_for_foreground_threads() {
            // A managed thread may remove itself from running while we are
            // waiting. Keep its handle rooted until WaitForSingleObject returns.
            Ref target = nullptr;
            const Root slots[] = { { &target, false } };
            Frame frame(slots);
            while (!error) {
                target = nullptr;
                for (Ref r : running) {
                    if (!resource<WinThread>(r)->background) { target = r; break; }
                }
                if (!target) return;
                // Recheck IsBackground periodically, including when a running
                // foreground thread changes its own status.
                wait_handle(target, 50u);
            }
        }
        static void finish_process(int code) {
        #if defined(WA_SMALL_POOL)
            small_pool.clear();
        #endif
            // The main thread still owns the heap gate. Returning through the
            // CRT with workers alive would let their final GC or thread-exit
            // code race destruction of the global root vectors and mutex.
            if (running.empty() && thread_roots.size() <= 1 && waiters.load() == 0) return;
            std::fflush(nullptr);
            ExitProcess(static_cast<UINT>(code));
        }
        """;

    internal const string WindowsThreads = """
        // Only one thread mutates the managed heap at a time. Registered frames
        // stay rooted while a thread is blocked in a native wait or lock.
        struct Resource {
            virtual ~Resource() {}
            virtual void trace() {}
        };
        struct MonitorState {
            CRITICAL_SECTION critical;
            CONDITION_VARIABLE cv;
            MonitorState() { InitializeCriticalSection(&critical); InitializeConditionVariable(&cv); }
            ~MonitorState() { DeleteCriticalSection(&critical); }
        };
        struct Attachment {
            std::unique_ptr<MonitorState> monitor;
            std::unique_ptr<Resource> resource;
        };
        static Attachment& attach(Ref r) {
            if (!r->attachment) r->attachment = new Attachment();
            return *r->attachment;
        }
        template<class T> static T* resource(Ref r) {
            return r && r->attachment ? static_cast<T*>(r->attachment->resource.get()) : nullptr;
        }
        template<class T> static T* set_resource(Ref r, T* value) {
            if (r) attach(r).resource.reset(value);
            else { delete value; return nullptr; }
            return value;
        }
        static void destroy_native(Ref r) { delete r->attachment; }
        static void mark_native(Ref r) {
            if (r->attachment && r->attachment->resource) r->attachment->resource->trace();
        }

        struct ThreadRoots {
            Frame** frames;
            Ref* exception;
            Ref current;
            Ref context;
            Ref culture;
        };
        WA_STATE std::vector<ThreadRoots*> thread_roots;
        WA_STATE std::vector<Ref> running;
        WA_STATE thread_local ThreadRoots local_roots WA_INIT({&Frame::top, &error, nullptr, nullptr, nullptr});
        WA_STATE thread_local bool owns_heap WA_INIT(false);
        WA_STATE thread_local uint32_t entry_depth WA_INIT(0), checkpoint_counter WA_INIT(0);
        WA_STATE std::mutex heap_gate;
        WA_STATE std::atomic<unsigned> waiters WA_INIT({0u});
        static void acquire_heap() {
            ++waiters;
        #if defined(WA_GC_STATS)
            const GcCounter start = gc_timestamp_ns();
        #endif
            heap_gate.lock();
        #if defined(WA_GC_STATS)
            const GcCounter elapsed = gc_timestamp_ns() - start;
        #endif
            --waiters;
            owns_heap = true;
        #if defined(WA_GC_STATS)
            // Record only after taking the gate. Include uncontended acquisitions.
            gc_stats.heap_locks.record(elapsed);
        #endif
        }
        static void release_heap() { owns_heap = false; heap_gate.unlock(); }
        struct ManagedExecution {
            bool entered;
            ManagedExecution() : entered(!owns_heap) {
                if (entered) acquire_heap();
                if (entry_depth++ == 0) thread_roots.push_back(&local_roots);
            }
            ~ManagedExecution() {
                if (--entry_depth == 0) {
                    thread_roots.erase(std::find(thread_roots.begin(), thread_roots.end(), &local_roots));
                    local_roots.current = nullptr;
                    local_roots.context = nullptr;
                    local_roots.culture = nullptr;
                    last_failure = nullptr;
                    delete failure_stack;
                    failure_stack = nullptr;
                }
                if (entered) release_heap();
            }
        };
        struct NativeWait {
            bool released;
            NativeWait() : released(owns_heap) { if (released) release_heap(); }
            void resume() { if (released) { acquire_heap(); released = false; } }
            ~NativeWait() { resume(); }
        };
        static void thread_checkpoint() {
            if ((++checkpoint_counter & 127u) == 0 && waiters.load(std::memory_order_relaxed) != 0) {
        #if defined(WA_GC_STATS)
                ++gc_stats.heap_lock_yields;
        #endif
                NativeWait pause;
                SwitchToThread();
            }
        }
        static inline void loop_checkpoint() {
            // Most loops run without a contender. Avoid accessing TLS on that
            // path, particularly on targets where thread_local is emulated.
            if (waiters.load(std::memory_order_relaxed)) thread_checkpoint();
        }
        static bool stack_available() {
            // VirtualQuery reports the base of the whole reserved stack, even
            // when Windows has only committed a few pages at its upper end.
            byte marker;
            MEMORY_BASIC_INFORMATION region = {};
            if (!VirtualQuery(&marker, &region, sizeof(region))) return false;
            const uintptr_t base = reinterpret_cast<uintptr_t>(region.AllocationBase);
            const uintptr_t pos = reinterpret_cast<uintptr_t>(&marker);
            return pos > base && pos - base >= (sizeof(void*) == 8 ? 128u : 64u) * 1024u;
        }
        static void trace_threads(InteriorRoots& interiors) {
            if (thread_roots.empty()) trace_frames(Frame::top, interiors);
            for (auto t : thread_roots) {
                mark(*t->exception);
                trace_frames(*t->frames, interiors);
                mark(t->current);
                mark(t->context);
                mark(t->culture);
            }
            for (Ref r : running) mark(r);
        }
        static MonitorState* monitor_of(Ref r) {
            if (!r) { raise(E_ArgumentNullException); return nullptr; }
            auto& m = attach(r).monitor;
            if (!m) m.reset(new MonitorState());
            return m.get();
        }
        static bool monitor_owned(Ref r) {
            MonitorState* m = monitor_of(r);
            return m && DWORD(reinterpret_cast<uintptr_t>(m->critical.OwningThread)) == GetCurrentThreadId();
        }
        static bool monitor_enter(Ref r, bool attempt, byte* taken = nullptr) {
            if (taken && load<byte>(taken)) { raise(E_ArgumentException); return false; }
            MonitorState* m = monitor_of(r);
            if (!m) return false;
            if (!TryEnterCriticalSection(&m->critical)) {
                if (attempt) return false;
                NativeWait wait;
                EnterCriticalSection(&m->critical);
            }
            if (taken) store<byte>(taken, 1);
            return true;
        }
        static void monitor_leave(Ref r) {
            if (!monitor_owned(r)) { if (!error) raise(E_InvalidOperationException); return; }
            LeaveCriticalSection(&monitor_of(r)->critical);
        }
        static bool monitor_wait(Ref r, uint32_t timeout) {
            if (!monitor_owned(r)) { if (!error) raise(E_InvalidOperationException); return false; }
            MonitorState* m = monitor_of(r);
            if (signed_bits(timeout) < -1) { raise(E_ArgumentOutOfRangeException); return false; }
            NativeWait wait;
            LONG levels = m->critical.RecursionCount;
            for (LONG i = 1; i < levels; ++i) LeaveCriticalSection(&m->critical);
            BOOL signaled = SleepConditionVariableCS(&m->cv, &m->critical, timeout);
            for (LONG i = 1; i < levels; ++i) EnterCriticalSection(&m->critical);
            return signaled != 0;
        }
        static void monitor_pulse(Ref r, bool all) {
            if (!monitor_owned(r)) { if (!error) raise(E_InvalidOperationException); return; }
            if (all) WakeAllConditionVariable(&monitor_of(r)->cv);
            else WakeConditionVariable(&monitor_of(r)->cv);
        }
        template<class T> static T read_volatile(byte* ptr) {
            T value = load<T>(ptr);
            std::atomic_thread_fence(std::memory_order_acquire);
            return value;
        }
        template<class T> static void write_volatile(byte* ptr, T value) {
            std::atomic_thread_fence(std::memory_order_release);
            store<T>(ptr, value);
        }
        template<class T> static T exchange_value(byte* ptr, T value) {
            T old = read_volatile<T>(ptr);
            write_volatile<T>(ptr, value);
            return old;
        }
        template<class T> static T compare_exchange_value(byte* ptr, T value, T comparand) {
            T old = read_volatile<T>(ptr);
            if (old == comparand) write_volatile<T>(ptr, value);
            return old;
        }
        template<class T> static T add_value(byte* ptr, T value) {
            T sum = read_volatile<T>(ptr) + value;
            write_volatile<T>(ptr, sum);
            return sum;
        }
        struct KernelHandle : Resource {
            HANDLE handle;
            KernelHandle() : handle(nullptr) {}
            void close() { if (handle && handle != INVALID_HANDLE_VALUE) CloseHandle(handle); handle = nullptr; }
            ~KernelHandle() { close(); }
        };
        static bool wait_handle(Ref r, uint32_t timeout) {
            auto k = resource<KernelHandle>(r);
            if (!k || !k->handle) { raise(E_InvalidOperationException); return false; }
            if (signed_bits(timeout) < -1) { raise(E_ArgumentOutOfRangeException); return false; }
            DWORD rc;
            HANDLE handle = k->handle;
            { NativeWait pause; rc = WaitForSingleObject(handle, timeout); }
            if (rc == WAIT_FAILED) raise(E_InvalidOperationException);
            return rc == WAIT_OBJECT_0;
        }
        static Ref create_event(uint32_t type, bool manual, bool initial) {
            Ref r = allocate(type, 0);
            if (r) {
                auto e = set_resource(r, new KernelHandle());
                e->handle = CreateEventW(nullptr, manual, initial, nullptr);
                if (!e->handle) raise(E_InvalidOperationException);
            }
            return r;
        }
        static bool change_event(Ref r, bool set) {
            auto e = resource<KernelHandle>(r);
            if (!e || !e->handle) { raise(E_InvalidOperationException); return false; }
            return (set ? SetEvent(e->handle) : ResetEvent(e->handle)) != 0;
        }
        static void close_kernel(Ref r) { auto e = resource<KernelHandle>(r); if (e) e->close(); }
        static void sleep_ms(uint32_t ms) {
            if (signed_bits(ms) < -1) { raise(E_ArgumentOutOfRangeException); return; }
            NativeWait pause;
            Sleep(ms);
        }
        static void sleep_ticks(uint64_t ticks) {
            const int64_t ms = signed_bits(ticks) / 10000;
            if (ms < -1 || ms > INT32_MAX) { raise(E_ArgumentOutOfRangeException); return; }
            sleep_ms(uint32_t(ms));
        }
        static uint32_t yield_thread() {
            NativeWait pause;
            return SwitchToThread() != 0;
        }
        static void spin_thread(uint32_t n) {
            if (signed_bits(n) <= 0) return;
            NativeWait pause;
            while (n--) YieldProcessor();
        }
        struct WinThread : KernelHandle {
            Ref start;
            void (*invoke)(Ref);
            DWORD id;
            bool background;
            int priority, apartment;
            std::wstring name;
            WinThread(Ref fn, void (*call)(Ref)) : start(fn), invoke(call), id(0), background(false), priority(2), apartment(2) {}
            void trace() override { mark(start); }
        };
        static Ref new_thread(uint32_t type, Ref fn, void (*invoke)(Ref)) {
            Ref r = allocate(type, 0);
            if (r) set_resource(r, new WinThread(fn, invoke));
            return r;
        }
        static Ref current_thread(uint32_t type) {
            if (local_roots.current) return local_roots.current;
            Ref r = new_thread(type, nullptr, nullptr);
            if (!r) return nullptr;
            auto t = resource<WinThread>(r);
            HANDLE process = GetCurrentProcess();
            DuplicateHandle(process, GetCurrentThread(), process, &t->handle, 0, FALSE, DUPLICATE_SAME_ACCESS);
            t->id = GetCurrentThreadId();
            return local_roots.current = r;
        }
        static void change_priority(Ref r, uint32_t priority) {
            auto t = resource<WinThread>(r);
            if (priority > 4u) { raise(E_ArgumentOutOfRangeException); return; }
            t->priority = int(priority);
            if (t->handle) SetThreadPriority(t->handle, t->priority - 2);
        }
        static void change_thread_name(Ref r, Ref name) {
            auto t = resource<WinThread>(r);
            t->name = wide(name);
            if (!t->handle) return;
            typedef HRESULT (WINAPI *SetDescription)(HANDLE, PCWSTR);
            static auto set = reinterpret_cast<SetDescription>(GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "SetThreadDescription"));
            if (set) set(t->handle, t->name.c_str());
        }
        static void reset_pool_worker() {
            // Explicit Thread instances never go through this path. Do not
            // carry the previous task's ambient state into unrelated work.
            local_roots.context = nullptr;
            local_roots.culture = nullptr;
            last_win_error = 0;
            last_failure = nullptr;
            if (failure_stack) failure_stack->clear();
            Ref r = local_roots.current;
            auto t = resource<WinThread>(r);
            t->background = true;
            if (t->priority != 2) change_priority(r, 2u);
            if (!t->name.empty()) change_thread_name(r, nullptr);
        }
        static DWORD WINAPI run_thread(void* ctx) {
            Ref r = static_cast<Ref>(ctx);
            ManagedExecution scope;
            local_roots.current = r;
            auto t = resource<WinThread>(r);
            auto hr = CoInitializeEx(nullptr, t->apartment == 0 ? COINIT_APARTMENTTHREADED : COINIT_MULTITHREADED);
            t->invoke(t->start);
            if (SUCCEEDED(hr)) CoUninitialize();
            if (error) {
                std::fprintf(stderr, "Unhandled worker exception: %s\n", type_name(error->type));
                print_failure();
                std::abort();
            }
            running.erase(std::find(running.begin(), running.end(), r));
            return 0;
        }
        static void start_thread(Ref r) {
            auto t = resource<WinThread>(r);
            if (t->handle || !t->invoke) { raise(E_InvalidOperationException); return; }
            running.push_back(r);
            t->handle = CreateThread(nullptr, 4 * 1024 * 1024, run_thread, r, STACK_SIZE_PARAM_IS_A_RESERVATION, &t->id);
            if (!t->handle) { running.pop_back(); raise(E_InvalidOperationException); return; }
            SetThreadPriority(t->handle, t->priority - 2);
            if (!t->name.empty()) {
                typedef HRESULT (WINAPI *SetDescription)(HANDLE, PCWSTR);
                static auto set = reinterpret_cast<SetDescription>(GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "SetThreadDescription"));
                if (set) set(t->handle, t->name.c_str());
            }
        }
        """;
}
