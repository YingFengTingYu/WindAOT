// The Objective-C VM boundary for System.Runtime.InteropServices.ObjectiveC.
// Included by dn2cpp_gc.cpp with the collector API visible. This is deliberately
// independent of AppKit/UIKit and of the contents of macios's NSObjectData.
#include "dn2cpp_objc_marshal.h"

namespace dn2cpp_objc
{
using BeginEnd = void (*)();
using Referenced = int32_t (*)(void*);
using Finalizing = void (*)(void*);
static BeginEnd beginEnd;
static Referenced referenced;
static Finalizing finalizing;
static std::atomic<intptr_t> sends[5];

// A long link keeps the tagged-memory identity stable through finalization
// and resurrection. Neither the peer nor either native word may be scanned as
// a managed root. The active tracking handles themselves are ordinary pooled
// weak handles. We promote the referent only when the native callback says so.
struct Peer
{
    Peer* next;
    GC_hidden_pointer hidden;
    intptr_t data[2];
    size_t handles;
    bool strong;
};
static Peer* peers;
static std::atomic<bool> sweepRequested{false};

template<class F> static void locked(F f)
{
    GC_call_with_alloc_lock([](void* p) -> void* { (*static_cast<F*>(p))(); return nullptr; }, &f);
}

static Peer* find_locked(Dn2CppObject* target)
{
    for (auto* p = peers; p; p = p->next)
        if (p->hidden == GC_HIDE_POINTER(target)) return p;
    return nullptr;
}

// The collector clears long links only after finalization and any
// resurrection. Unlink stale entries under the collector lock, then release
// their native allocations from a mutator, never from a collection callback.
static void sweep()
{
    if (!sweepRequested.load(std::memory_order_acquire)) return;
    Peer* retired = nullptr;
    locked([&] {
        if (!sweepRequested.exchange(false, std::memory_order_acq_rel)) return;
        for (Peer** cursor = &peers; *cursor;)
        {
            auto* p = *cursor;
            if (p->hidden || p->handles) { cursor = &p->next; continue; }
            *cursor = p->next;
            p->next = retired;
            retired = p;
        }
    });
    while (retired)
    {
        auto* old = retired;
        retired = old->next;
        delete old;
    }
}

static Peer* get(Dn2CppObject* target)
{
    if (!target) dn2cpp_throw_argument_null_param("obj");
    sweep();
    bool initialized = false;
    Peer* result = nullptr;
    locked([&] {
        initialized = beginEnd != nullptr;
        result = find_locked(target);
    });
    if (!initialized)
        dn2cpp_throw_invalid_operation_msg("ObjectiveCMarshal has not been initialized.");
    if (result) return result;
    const auto* type = target->type;
    if (!type->finalizer()) type = nullptr;
    while (type && !(type->reflection().activation & DN2CPP_TA_OBJC_TRACKED)) type = type->base;
    if (!type || !GC_base(target))
        dn2cpp_throw_invalid_operation_msg("Objective-C tracking requires ObjectiveCTrackedType and a finalizer.");

    auto* entry = new (std::nothrow) Peer{};
    if (!entry) dn2cpp_throw_out_of_memory();
    entry->hidden = GC_HIDE_POINTER(target);
    auto** link = reinterpret_cast<void**>(&entry->hidden);
    if (GC_register_long_link(link, target) != GC_SUCCESS)
    {
        delete entry;
        dn2cpp_throw_out_of_memory();
    }
    // A concurrent request may have published this identity during allocation.
    // Collector APIs acquiring the allocation lock stay outside the callback.
    locked([&] {
        result = find_locked(target);
        if (!result)
        {
            entry->next = peers;
            peers = result = entry;
        }
    });
    if (result != entry)
    {
        GC_unregister_long_link(link);
        delete entry;
    }
    return result;
}

// A tracking GCHandle can be cleared and subsequently assigned again.
// Count the current target's registered identity, just as NativeAOT's
// IsTrackedReference consults tagged memory on the current object.
static void retarget(void*& tracked, Dn2CppObject* target)
{
    locked([&] {
        auto* previous = static_cast<Peer*>(tracked);
        auto* next = target ? find_locked(target) : nullptr;
        if (previous == next) return;
        if (next) ++next->handles;
        if (previous && --previous->handles == 0 && !previous->hidden)
            sweepRequested.store(true, std::memory_order_release);
        tracked = next;
    });
}

static void event_locked(GC_EventType event)
{
    if (!beginEnd) return;
    // macios serializes release of framework peers with a mutex. Take it
    // before suspending mutators, never while a suspended thread may own it.
    if (event == GC_EVENT_RECLAIM_END && peers)
        sweepRequested.store(true, std::memory_order_release);
    else if (event == GC_EVENT_PRE_STOP_WORLD || event == GC_EVENT_POST_START_WORLD)
        beginEnd();
    else if (event == GC_EVENT_POST_STOP_WORLD)
        for (auto* p = peers; p; p = p->next)
            p->strong = p->hidden && p->handles && referenced(p->data) != 0;
}

static GC_ms_entry* mark_locked(GC_ms_entry* top, GC_ms_entry* limit)
{
    for (auto* p = peers; p; p = p->next)
    {
        if (!p->strong || !p->hidden) continue;
        void* object = GC_REVEAL_POINTER(p->hidden);
        // Boehm traces children and dependent handles after the extra roots.
        if (!GC_is_marked(object))
            top = GC_mark_and_push(object, top, limit, &object);
    }
    return top;
}

static void queued(Dn2CppObject* target)
{
    locked([&] {
        if (auto* p = find_locked(target)) finalizing(p->data);
    });
}

// Darwin TLV storage is not necessarily scanned. Keep a managed exception
// rooted across the native trampoline and release the slot on thread exit.
struct Pending
{
    Dn2CppGCHandle handle;
    ~Pending() { if (handle.cell) dn2cpp_gchandle_free(&handle); }
};
DN2CPP_THREAD_SLOT(Pending, pending)
}

int32_t dn2cpp_objc_initialize(intptr_t beginEnd, intptr_t referenced, intptr_t finalizing)
{
    if (!beginEnd || !referenced || !finalizing) return 0;
    bool initialized = false;
    dn2cpp_objc::locked([&] {
        if (dn2cpp_objc::beginEnd) return;
        dn2cpp_objc::beginEnd = reinterpret_cast<dn2cpp_objc::BeginEnd>(beginEnd);
        dn2cpp_objc::referenced = reinterpret_cast<dn2cpp_objc::Referenced>(referenced);
        dn2cpp_objc::finalizing = reinterpret_cast<dn2cpp_objc::Finalizing>(finalizing);
        initialized = true;
    });
    return initialized;
}

intptr_t* dn2cpp_objc_tracking_memory(Dn2CppObject* target)
{
    return dn2cpp_objc::get(target)->data;
}

int32_t dn2cpp_objc_set_message_send(int32_t kind, intptr_t function)
{
    intptr_t expected = 0;
    return static_cast<unsigned>(kind) < 5 && function &&
        dn2cpp_objc::sends[kind].compare_exchange_strong(expected, function);
}

intptr_t dn2cpp_objc_get_message_send(int32_t kind)
{
    return dn2cpp_objc::sends[kind].load(std::memory_order_acquire);
}

void dn2cpp_objc_set_pending_exception(Dn2CppObject* exception)
{
    auto& handle = dn2cpp_objc::pending().handle;
    if (handle.cell) dn2cpp_gchandle_free(&handle);
    if (exception) handle = dn2cpp_gchandle_alloc(exception, nullptr, 2);
}

void dn2cpp_objc_throw_pending()
{
    auto& handle = dn2cpp_objc::pending().handle;
    if (!handle.cell) return;
    auto* exception = dn2cpp_gchandle_target(handle);
    dn2cpp_gchandle_free(&handle);
    dn2cpp_throw(exception);
}
