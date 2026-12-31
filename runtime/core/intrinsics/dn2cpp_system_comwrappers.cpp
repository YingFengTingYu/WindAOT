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

// Projected CCW references occupy the low 31 bits. Destruction and tracker
// state have separate bits in the same word. Unsupported tracker requests
// are rejected before construction, so neither can be a live ordinary CCW.
constexpr uint64_t maxRefs = 0x7fffffffu;
constexpr int32_t e_nointerface = static_cast<int32_t>(0x80004002u);
constexpr int32_t e_pointer = static_cast<int32_t>(0x80004003u);
constexpr int32_t e_fail = static_cast<int32_t>(0x80004005u);

std::mutex& transition()
{
    static std::mutex& mutex = dn2cpp_never_destroyed<std::mutex>();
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

// Managed reactivation has a live owner to publish. A stale native pointer
// cannot perform this transition. Never free wrapper storage on Release,
// because the same managed object may be exported again.
uint32_t retain(const Contract* api, void* wrapper, Dn2CppObject* holder, Dn2CppObject* instance)
{
    std::lock_guard<std::mutex> guard(transition());
    int64_t* count = counter(api, wrapper);
    uint64_t n = current(count);
    if (n >= maxRefs) return 0;
    if (!n)
    {
        if (!holder || !instance) return 0;
        intptr_t handle = api->handle(wrapper);
        if (!handle) return 0;
        api->setObject(holder, instance);
        dn2cpp_gchandle_internal_set(handle, holder);
    }
    return static_cast<uint32_t>(dn2cpp_interlocked_add_i8(count, 1));
}

uint32_t DN2CPP_CCW_CALL add_ref(intptr_t dispatch) noexcept
{
    try
    {
        dn2cpp_gc_ensure_thread_registered();
        const auto* api = callbacks.load(std::memory_order_acquire);
        return api && dispatch ? retain(api, owner(dispatch), nullptr, nullptr) : 0;
    }
    catch (...) { return 0; }
}

uint32_t DN2CPP_CCW_CALL release_ref(intptr_t dispatch) noexcept
{
    try
    {
        dn2cpp_gc_ensure_thread_registered();
        const auto* api = callbacks.load(std::memory_order_acquire);
        if (!api || !dispatch) return UINT32_MAX;
        void* wrapper = owner(dispatch);
        std::lock_guard<std::mutex> guard(transition());
        int64_t* count = counter(api, wrapper);
        uint64_t n = current(count);
        if (n == 0 || n > maxRefs) return UINT32_MAX;
        if (n > 1) return static_cast<uint32_t>(dn2cpp_interlocked_add_i8(count, -1));
        intptr_t handle = api->handle(wrapper);
        Dn2CppObject* holder = dn2cpp_gchandle_internal_get(handle);
        if (!holder) return UINT32_MAX;
        dn2cpp_interlocked_add_i8(count, -1);
        // The CWT dependent is scanned strongly. Break its edge back to the
        // key as well as retiring the external root. Reacquisition receives
        // the live key from the original managed lookup and restores both.
        api->setObject(holder, nullptr);
        dn2cpp_gchandle_internal_set(handle, nullptr);
        return 0;
    }
    catch (...) { return UINT32_MAX; }
}

int32_t DN2CPP_CCW_CALL query_interface(intptr_t dispatch, const void* iid, void* result) noexcept
{
    if (!result) return e_pointer;
    intptr_t found = 0;
    std::memcpy(result, &found, sizeof(found));
    if (!dispatch || !iid) return e_pointer;
    try
    {
        dn2cpp_gc_ensure_thread_registered();
        Dn2CppTaskEntryScope entry;
        const auto* api = callbacks.load(std::memory_order_acquire);
        if (!api) return e_fail;
        void* wrapper = owner(dispatch);
        // The caller owns a reference. In particular, no runtime lock may
        // surround ICustomQueryInterface, which may reenter the wrapper.
        Dn2CppObject* holder = dn2cpp_gchandle_internal_get(api->handle(wrapper));
        if (!holder) return e_fail;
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
    const intptr_t q = reinterpret_cast<intptr_t>(&query_interface);
    const intptr_t a = reinterpret_cast<intptr_t>(&add_ref);
    const intptr_t r = reinterpret_cast<intptr_t>(&release_ref);
    std::memcpy(query, &q, sizeof(q));
    std::memcpy(addRef, &a, sizeof(a));
    std::memcpy(release, &r, sizeof(r));
}

intptr_t dn2cpp_ccw_tagged_version()
{
    return reinterpret_cast<intptr_t>(&is_current);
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
