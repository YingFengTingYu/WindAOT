// .NET 11 ComWrappers callable wrappers. CoreLib owns the interface map,
// dispatch storage, identity cache and finalizer. Only the native callbacks
// and the transition between a managed owner and an external GC root live here.
#include "dn2cpp_core.h"
#include <mutex>
#ifdef DN2CPP_USE_BOEHM_GC
#include <gc.h>
#endif

#if defined(_WIN32) && (defined(_M_IX86) || defined(__i386__))
#define DN2CPP_CCW_CALL __stdcall
#else
#define DN2CPP_CCW_CALL
#endif

namespace
{
using Contract = Dn2CppCcwContract;
Dn2CppAtomicConstPtr<Contract> callbacks{nullptr};

// The winning GetReferenceTrackerManager transfers one COM reference to
// this runtime for the lifetime of the image. CoreLib installs its own
// IReferenceTrackerHost, and releases every losing reference itself.
std::atomic<intptr_t> trackerManager{0};
std::atomic<intptr_t> trackerCacheHandle{0};

void require_tracker()
{
    if (!dn2cpp_ccw_tracker_vtable())
        dn2cpp_throw_platform_not_supported("COM reference tracker support is unavailable");
}

#ifdef GC_WIND_COOPERATIVE
using CcwCallback = Dn2CppGcCallbackScope;
#else
struct CcwCallback
{
    CcwCallback() { dn2cpp_gc_ensure_thread_registered(); }
};
#endif

// CoreLib ManagedObjectWrapper.RefCount packs two independent counters
// around a destruction bit. Never carry/borrow between the three fields.
enum class Ref { com, tracker };
constexpr uint32_t maxCom = 0x7fffffffu;
constexpr uint64_t destroyed = 0x80000000u;
constexpr int64_t trackerUnit = INT64_C(1) << 32;
constexpr int32_t accessing_ccw = static_cast<int32_t>(0x80131544u);
constexpr int32_t e_nointerface = static_cast<int32_t>(0x80004002u);
constexpr int32_t e_pointer = static_cast<int32_t>(0x80004003u);
constexpr int32_t e_fail = static_cast<int32_t>(0x80004005u);

std::mutex& transition()
{
    DN2CPP_LOCAL_STATIC(std::mutex&, mutex, dn2cpp_never_destroyed<std::mutex>());
    return mutex;
}

// ComInterfaceDispatch points to one vtable slot. CoreLib aligns each
// block of seven slots (64-bit) or three slots (32-bit) with an initial
// back-pointer. Use bytes to avoid aliasing a generated dispatch struct.
void* owner(intptr_t dispatch)
{
    constexpr uintptr_t mask = sizeof(void*) == 8 ? 63u : 15u;
    void* wrapper;
    std::memcpy(&wrapper, reinterpret_cast<const void*>(static_cast<uintptr_t>(dispatch) & ~mask), sizeof(wrapper));
    return wrapper;
}

int64_t* counter(const Contract* api, void* wrapper)
{
    return reinterpret_cast<int64_t*>(api->count(wrapper));
}

uint64_t current(int64_t* count)
{
    return static_cast<uint64_t>(dn2cpp_interlocked_read_i8(count));
}

uint32_t refs(uint64_t n, Ref kind)
{
    return kind == Ref::com ? static_cast<uint32_t>(n) & maxCom : static_cast<uint32_t>(n >> 32);
}

// Managed reactivation has a live owner to publish. A stale native pointer
// cannot perform this transition. Never free wrapper storage on Release,
// because the same managed object may be exported again.
uint32_t retain(const Contract* api, void* wrapper, Dn2CppObject* holder, Dn2CppObject* instance, Ref kind = Ref::com)
{
    std::lock_guard<std::mutex> guard(transition());
    int64_t* count = counter(api, wrapper);
    uint64_t n = current(count);
    if ((n & destroyed) || refs(n, kind) == (kind == Ref::com ? maxCom : UINT32_MAX)) return 0;
    if (!n)
    {
        if (!holder || !instance) return 0;
        intptr_t handle = api->handle(wrapper);
        if (!handle) return 0;
        api->setObject(holder, instance);
        dn2cpp_gchandle_internal_set(handle, holder);
    }
    return refs(dn2cpp_interlocked_add_i8(count, kind == Ref::com ? 1 : trackerUnit), kind);
}

template<Ref kind>
uint32_t DN2CPP_CCW_CALL add_ref(intptr_t dispatch) noexcept
{
    try
    {
        CcwCallback callback;
        const auto* api = callbacks.load(std::memory_order_acquire);
        return api && dispatch ? retain(api, owner(dispatch), nullptr, nullptr, kind) : 0;
    }
    catch (...) { return 0; }
}

template<Ref kind>
uint32_t DN2CPP_CCW_CALL release_ref(intptr_t dispatch) noexcept
{
    try
    {
        CcwCallback callback;
        const auto* api = callbacks.load(std::memory_order_acquire);
        if (!api || !dispatch) return UINT32_MAX;
        void* wrapper = owner(dispatch);
        std::lock_guard<std::mutex> guard(transition());
        int64_t* count = counter(api, wrapper);
        uint64_t n = current(count);
        if ((n & destroyed) || !refs(n, kind)) return UINT32_MAX;
        constexpr int64_t unit = kind == Ref::com ? 1 : trackerUnit;
        // Outside a coordinated XAML graph walk, CoreLib uses global pegging.
        // A tracker reference can be the only edge into the managed heap.
        // Keep the root until *both* counts reach zero, including after Unpeg.
        if (n != unit) return refs(dn2cpp_interlocked_add_i8(count, -unit), kind);
        intptr_t handle = api->handle(wrapper);
        Dn2CppObject* holder = dn2cpp_gchandle_internal_get(handle);
        if (!holder) return UINT32_MAX;
        dn2cpp_interlocked_add_i8(count, -unit);
        // The CWT dependent is scanned strongly. Break its edge back to the
        // key as well as retiring the external root. Reacquisition receives
        // the live key from the original managed lookup and restores both.
        api->setObject(holder, nullptr);
        dn2cpp_gchandle_internal_set(handle, nullptr);
        return 0;
    }
    catch (...) { return UINT32_MAX; }
}

template<bool peg>
int32_t DN2CPP_CCW_CALL set_peg(intptr_t dispatch) noexcept
{
    if (!dispatch) return e_pointer;
    try
    {
        CcwCallback callback;
        const auto* api = callbacks.load(std::memory_order_acquire);
        if (!api) return e_fail;
        void* wrapper = owner(dispatch);
        std::lock_guard<std::mutex> guard(transition());
        uint64_t n = current(counter(api, wrapper));
        if (!n || (n & destroyed)) return accessing_ccw;
        // CreateComInterfaceFlagsEx.IsPegged is a bit, not another count.
        if (peg) dn2cpp_interlocked_or_i4(api->flags(wrapper), INT32_MIN);
        else dn2cpp_interlocked_and_i4(api->flags(wrapper), INT32_MAX);
        return 0;
    }
    catch (...) { return e_fail; }
}

int32_t DN2CPP_CCW_CALL query_interface(intptr_t dispatch, const void* iid, void* result) noexcept
{
    if (!result) return e_pointer;
    intptr_t found = 0;
    std::memcpy(result, &found, sizeof(found));
    if (!dispatch || !iid) return e_pointer;
    try
    {
        CcwCallback callback;
        Dn2CppTaskEntryScope entry;
        const auto* api = callbacks.load(std::memory_order_acquire);
        if (!api) return e_fail;
        void* wrapper = owner(dispatch);
        // The caller owns a reference. In particular, no runtime lock may
        // surround ICustomQueryInterface, which may reenter the wrapper.
        Dn2CppObject* holder = dn2cpp_gchandle_internal_get(api->handle(wrapper));
        if (!holder) return accessing_ccw;
        found = api->runtimeInterface(wrapper, iid);
        if (!found)
        {
            // CoreLib's unmanaged CallICustomQueryInterface bridge catches
            // a managed exception and falls back to the static interface map.
            int32_t status = -1;
            try { status = api->customInterface(holder, iid, &found); }
            catch (const Dn2CppException&) { found = 0; }
            if (status == 0) // Handled: the managed implementation supplied the reference.
            {
                if (!found) return e_nointerface;
                std::memcpy(result, &found, sizeof(found));
                return 0;
            }
            if (status == 2) return e_nointerface; // Failed
            found = api->userInterface(wrapper, iid);
        }
        if (!found) return e_nointerface;
        if (!retain(api, wrapper, nullptr, nullptr)) return e_fail;
        std::memcpy(result, &found, sizeof(found));
        return 0;
    }
    catch (...) { return e_fail; }
}

int32_t DN2CPP_CCW_CALL is_current(intptr_t, intptr_t version) noexcept
{
    return version == reinterpret_cast<intptr_t>(&is_current) ? 0 : e_fail;
}

// These are static COM helpers with process lifetime, not callable wrappers.
// The CoreLib GetUntrackedIUnknownImpl path uses a single function for both.
uint32_t DN2CPP_CCW_CALL untracked(intptr_t) noexcept { return 1; }
} // namespace

void dn2cpp_ccw_iunknown(void* query, void* addRef, void* release)
{
    dn2cpp_enable_native_delegate_callback_gc_registration();
    dn2cpp_ccw_iunknown_addresses(query, addRef, release);
}

void dn2cpp_ccw_iunknown_addresses(void* query, void* addRef, void* release)
{
    const intptr_t q = reinterpret_cast<intptr_t>(&query_interface);
    // Resolve the specialization before the pointer-to-integer conversion.
    // VC 19.16 rejects the direct cast of a __stdcall template on x86.
    const auto a = &add_ref<Ref::com>;
    const auto r = &release_ref<Ref::com>;
    static_assert(sizeof(a) == sizeof(intptr_t), "COM method pointer size");
    std::memcpy(query, &q, sizeof(q));
    std::memcpy(addRef, &a, sizeof(a));
    std::memcpy(release, &r, sizeof(r));
}

intptr_t dn2cpp_ccw_tracker_vtable()
{
#if defined(DN2CPP_WINDOWS_APP) && !defined(DN2CPP_LEGACY_WINDOWS)
    // IReferenceTrackerTarget inherits IUnknown. Only slots 3 and 4 touch
    // the tracker count. QI always hands the caller an ordinary COM ref.
    static const intptr_t vtable[] = {
        reinterpret_cast<intptr_t>(&query_interface),
        reinterpret_cast<intptr_t>(&add_ref<Ref::com>),
        reinterpret_cast<intptr_t>(&release_ref<Ref::com>),
        reinterpret_cast<intptr_t>(&add_ref<Ref::tracker>),
        reinterpret_cast<intptr_t>(&release_ref<Ref::tracker>),
        reinterpret_cast<intptr_t>(&set_peg<true>),
        reinterpret_cast<intptr_t>(&set_peg<false>)
    };
    return reinterpret_cast<intptr_t>(vtable);
#else
    return 0;
#endif
}

intptr_t dn2cpp_ccw_tagged_version()
{
    return reinterpret_cast<intptr_t>(&is_current);
}

int32_t dn2cpp_tracker_has_manager()
{
    require_tracker();
    return trackerManager.load(std::memory_order_acquire) != 0;
}

int32_t dn2cpp_tracker_try_register_manager(intptr_t manager)
{
    require_tracker();
    if (!manager) dn2cpp_throw_invalid_operation();
    // SetReferenceTrackerHost can synchronously call a managed host method
    // on a native thread, before the first ordinary CCW has been exported.
    dn2cpp_enable_native_delegate_callback_gc_registration();
    intptr_t empty = 0;
    return trackerManager.compare_exchange_strong(empty, manager);
}

int32_t dn2cpp_tracker_global_pegging()
{
    // CoreCLR only switches global pegging off between the start and end
    // of a coordinated external graph walk. Boehm does not provide that
    // protocol. The root above retires when both counts reach zero,
    // but a cycle spanning XAML and managed objects can remain alive.
    if (dn2cpp_ccw_tracker_vtable()) return 1;
    dn2cpp_throw_platform_not_supported("COM reference tracker support is unavailable");
}

void dn2cpp_tracker_register_cache(Dn2CppObject* cache)
{
    if (!dn2cpp_tracker_has_manager() || !cache) dn2cpp_throw_invalid_operation();
    // Store the GCHandleSet itself, never the incoming stack address or a
    // snapshot of its entries. The entries stay weak. CoreLib's host uses
    // this same set and its modification lock to detach the RCWs matching
    // the current COM context on NotifyEndOfReferenceTrackingOnThread.
    intptr_t handle = dn2cpp_gchandle_internal_alloc(cache, 2);
    intptr_t previous = 0;
    if (!trackerCacheHandle.compare_exchange_strong(previous, handle))
    {
        dn2cpp_gchandle_internal_free(handle);
        if (dn2cpp_gchandle_internal_get(previous) != cache)
            dn2cpp_throw_invalid_operation();
    }
}

void dn2cpp_tracker_before_release(intptr_t tracker) noexcept
{
    // CoreCLR does this after scanning roots. Boehm cannot safely call COM
    // under its collector lock. Notify later on the managed finalizer thread
    // while the wrapper still holds its native references. The HRESULT is
    // advisory at teardown and must not prevent ReleaseFromTrackerSource.
    using Disconnect = int32_t (DN2CPP_CCW_CALL *)(intptr_t);
    const intptr_t* vtable;
    std::memcpy(&vtable, reinterpret_cast<void*>(tracker), sizeof(vtable));
    Disconnect disconnect;
    std::memcpy(&disconnect, vtable + 4, sizeof(disconnect));
    (void)disconnect(tracker);
}

void* dn2cpp_ccw_untracked_ref()
{
    return reinterpret_cast<void*>(&untracked);
}

void dn2cpp_ccw_register(const Dn2CppCcwContract* contract)
{
    const Contract* previous = nullptr;
    if (!callbacks.compare_exchange_strong(previous, contract) && previous != contract)
        dn2cpp_throw_platform_not_supported("Multiple CoreLib COM callable wrapper implementations");
}

intptr_t dn2cpp_ccw_allocate_handle(Dn2CppObject* key, void* releaserSlot)
{
    if (!callbacks.load(std::memory_order_acquire) || !key || !releaserSlot)
        dn2cpp_throw_invalid_operation();
#ifdef DN2CPP_USE_BOEHM_GC
    // CWT entries can outlive their keys until the next resize. When a
    // short weak key dies, clear this one strong edge to CoreLib's releaser
    // so that its finalizer can retire the token and the native allocation
    // even if the table is never used again. A live COM root keeps the key
    // alive. Immortal image objects are outside the collector's heap.
    if (GC_base(key) == key && GC_base(releaserSlot) != nullptr)
    {
        int rc = GC_general_register_disappearing_link(static_cast<void**>(releaserSlot), key);
        if (rc == GC_NO_MEMORY) dn2cpp_throw_out_of_memory();
        // In leak-finding mode GC_UNIMPLEMENTED leaves the releaser owned
        // by the holder until the ordinary CWT cleanup.
    }
#endif
    // Allocate an initially empty, stable Normal token. A loser of the
    // ConditionalWeakTable.GetOrAdd race never acquires an external root.
    // ManagedObjectWrapper.Destroy releases the token via GCHandle.InternalFree.
    return dn2cpp_gchandle_internal_alloc(nullptr, 2);
}

uint32_t dn2cpp_ccw_acquire(void* wrapper, Dn2CppObject* holder, Dn2CppObject* instance)
{
    const auto* api = callbacks.load(std::memory_order_acquire);
    if (!api || !wrapper || !holder || !instance) dn2cpp_throw_invalid_operation();
    uint32_t count = retain(api, wrapper, holder, instance);
    if (!count) dn2cpp_throw_invalid_operation();
    return count;
}
