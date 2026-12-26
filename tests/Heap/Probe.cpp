// Compile against an unsplit generated executable or the Physics export sample.
#define main managed_program_main
#define wmain managed_program_wmain
#include "program.cpp"
#undef wmain
#undef main

#if !defined(WA_GC_STATS)
#error "Build this probe with WINDAOT_GC_STATS=1"
#endif
#if defined(WA_PROBE_ASAN) && defined(WA_SMALL_POOL)
#error "AddressSanitizer must see every managed free"
#endif
#if defined(WA_PROBE_ASAN)
#include <sanitizer/asan_interface.h>
#endif
#if defined(WA_PROBE_PHYSICS)
extern "C" float sample_force(int32_t direction, int32_t frame) {
    return float(direction) * float(frame - 100);
}
#endif

// Optional GNU ld wrappers test allocator failure without exhausting the host.
#if defined(WA_PROBE_WRAP)
static unsigned fail_next, allocated, released, null_releases;
static bool tracking;
extern "C" void* __real_calloc(size_t, size_t);
extern "C" void __real_free(void*);
extern "C" void* __wrap_calloc(size_t n, size_t size) {
    if (fail_next) { --fail_next; return nullptr; }
    void* p = __real_calloc(n, size);
    if (tracking && p) ++allocated;
    return p;
}
extern "C" void __wrap_free(void* p) {
    if (tracking) {
        if (p) ++released;
        else ++null_releases;
    }
    __real_free(p);
}
#endif

#if defined(WA_WINDOWS)
struct CountedResource : wa::Resource {
    unsigned& count;
    explicit CountedResource(unsigned& n) : count(n) {}
    ~CountedResource() override { ++count; }
};
#endif

#define CHECK(expr) do { if (!(expr)) { \
    std::fprintf(stderr, "Heap probe failed at line %d: %s\n", __LINE__, #expr); \
    return 1; \
} } while (false)

#if defined(WA_WINDOWS)
static unsigned finalizer_runs;
static wa::Ref resurrected;
static void collect_in_finalizer(wa::Ref object) {
    ++finalizer_runs;
    wa::collect(); // Only the runtime's current-finalizer frame keeps object alive.
    resurrected = object;
}

static int check_windows_roots() {
    using namespace wa;
    // Use string_type for synthetic objects without ordinary reference slots.
    Ref a = nullptr, b = nullptr, key = nullptr, middle = nullptr, value = nullptr;
    Ref weak_key = nullptr, weak_value = nullptr;
    const Root slots[] = {{&a, false}, {&b, false}, {&key, false}, {&middle, false},
        {&value, false}, {&weak_key, false}, {&weak_value, false}, {&resurrected, false}};
    Frame frame(slots);
    // Register the second table first so finding the value needs another pass.
    b = weak_table(string_type);
    a = weak_table(string_type);
    key = allocate(string_type, 0);
    middle = allocate(string_type, 0);
    value = allocate(string_type, 0);
    CHECK(a && b && key && middle && value);
    CHECK(weak_access(a, key, middle, nullptr, 2) && weak_access(b, middle, value, nullptr, 2));
    set_resource(value, new InvocationList())->items.push_back(key);
    weak_key = weak_new(string_type, key);
    weak_value = weak_new(string_type, value);
    CHECK(weak_key && weak_value);
    uintptr_t handle = handle_new(key);
    key = middle = value = nullptr;
    collect();
    CHECK(load<Ref>(data(weak_key)) == handle_read(handle) && load<Ref>(data(weak_value)));
    handle_free(addr(handle));
    collect();
    CHECK(!load<Ref>(data(weak_key)) && !load<Ref>(data(weak_value)));
    CHECK(resource<WeakTable>(a)->entries.empty() && resource<WeakTable>(b)->entries.empty());
    for (int i = 0; i < 3; ++i) CHECK(allocate(string_type, 0));
    CHECK(!load<Ref>(data(weak_key)) && !load<Ref>(data(weak_value)));
    a = b = weak_key = weak_value = nullptr;
    collect();
    CHECK(!heap && weak_refs.empty() && weak_tables.empty() && gc_handles.empty());

    unsigned destroyed = 0;
    value = allocate(string_type, 0);
    CHECK(value && set_resource(value, new CountedResource(destroyed)));
    finalizers[value] = collect_in_finalizer;
    value = nullptr;
    const GcCounter before = gc_stats.pauses.count;
    collect();
    CHECK(gc_stats.pauses.count == before + 2 && finalizer_runs == 1);
    CHECK(resurrected && heap == resurrected && !destroyed && !finalizing);
    CHECK(finalizers.empty() && finalizer_queue.empty());
    resurrected = nullptr;
    collect();
    CHECK(!heap && destroyed == 1 && finalizer_runs == 1 && !error);
    sweep();
    return 0;
}
#endif

int main() {
    using namespace wa;
#if defined(WA_WINDOWS)
    ManagedExecution execution;
#endif
    CHECK(check_target());
    CHECK(!heap && !pending && !error && live_bytes == 0);
#if defined(WA_WINDOWS)
    CHECK(check_windows_roots() == 0);
#endif
    wa::byte* p = nullptr;
    const Root slots[] = { { &p, true } };
    Frame frame(slots);
    for (size_t size = 0; size <= 33; ++size) {
        Ref owner = allocate(string_type, size);
        CHECK(owner != nullptr);
        const GcCounter hits = gc_stats.interior_hits;
        // Only the empty slice at the exact end of the allocation is rooted.
        p = data(owner) + size;
        collect();
        CHECK(heap == owner && gc_stats.interior_hits == hits + 1);

        // Two non-heap addresses straddle the heap. Neither is dereferenced.
        InteriorRoots outside;
        outside.items[0] = UINTPTR_MAX;
        outside.items[1] = 1;
        outside.count = 2;
        const GcCounter scans = gc_stats.interior_scanned_objects;
        const GcCounter skipped = gc_stats.interior_skipped_batches;
        outside.flush();
        CHECK(!pending && !owner->marked);
#if defined(WA_INTERIOR_RANGE)
        CHECK(gc_stats.interior_scanned_objects == scans);
        CHECK(gc_stats.interior_skipped_batches == skipped + 1);
#else
        CHECK(gc_stats.interior_scanned_objects == scans + 1);
        CHECK(gc_stats.interior_skipped_batches == skipped);
#endif
        p = nullptr;
#if defined(WA_PROBE_ASAN)
        const uintptr_t freed = reinterpret_cast<uintptr_t>(owner);
#endif
        collect();
        CHECK(!heap && !pending && live_bytes == 0);
#if defined(WA_PROBE_ASAN)
        CHECK(__asan_address_is_poisoned(reinterpret_cast<void*>(freed)));
#endif
#if defined(WA_INTERIOR_RANGE)
        CHECK(heap_low == UINTPTR_MAX && heap_high == 0);
#endif
    }
    sweep();
#if defined(WA_SMALL_POOL)
    CHECK(!small_pool.cached_bytes);
    // Exercise each exact-size bin, including repeated zero-length objects.
    for (size_t i = 0; i <= SmallPool::max_payload + 2; ++i) {
        const size_t size = i < 2 ? 0 : i - 2;
        Ref r = allocate(string_type, size, 17);
        CHECK(r && reinterpret_cast<uintptr_t>(r) % alignof(Object) == 0);
        const uintptr_t address = reinterpret_cast<uintptr_t>(r);
        r->shape = static_cast<uint32_t*>(std::malloc(sizeof(uint32_t)));
        CHECK(r->shape);
        std::memset(data(r), 0xa5, size);
#if defined(WA_WINDOWS)
        unsigned destroyed = 0;
        set_resource(r, new CountedResource(destroyed));
        CHECK(monitor_of(r));
#endif
        collect();
        CHECK(!heap && live_bytes == 0 && small_pool.cached_bytes == sizeof(Object) + size);
#if defined(WA_WINDOWS)
        CHECK(destroyed == 1);
#endif
        const GcCounter reused = gc_stats.pool_reuses;
        Ref fresh = allocate(string_type, size);
        CHECK(reinterpret_cast<uintptr_t>(fresh) == address && small_pool.cached_bytes == 0);
        CHECK(gc_stats.pool_reuses == reused + 1 && !fresh->marked && !fresh->pending);
        CHECK(!fresh->shape && fresh->length == 0 && fresh->bytes == size);
#if defined(WA_WINDOWS)
        CHECK(!fresh->attachment);
#endif
        for (size_t j = 0; j < size; ++j) CHECK(data(fresh)[j] == 0);
        sweep();
        CHECK(!heap && !live_bytes && !small_pool.cached_bytes);
    }
    CHECK(allocate(string_type, SmallPool::max_payload + 1));
    CHECK(allocate(string_type, 128 * 1024));
    collect();
    CHECK(!small_pool.cached_bytes);

#if !defined(WINDAOT_GC_STRESS)
    // Hold a full allocation wave until an explicit collection. The excess
    // must be returned to the allocator even if the cache remains hot.
    next_collection = SIZE_MAX;
    const size_t size = 4;
    const size_t block = sizeof(Object) + size;
    const size_t capacity = SmallPool::byte_limit / block;
#if defined(WA_PROBE_WRAP)
    tracking = true;
#endif
    for (size_t i = 0; i < capacity + 32; ++i) CHECK(allocate(string_type, size));
    collect();
    CHECK(small_pool.cached_bytes == capacity * block);
    CHECK(gc_stats.peak_pool_cached_bytes == capacity * block);
    CHECK(gc_stats.post_gc_pool_bytes_sum >= gc_stats.peak_pool_cached_bytes);
#if defined(WA_PROBE_WRAP)
    CHECK(allocated == capacity + 32 && released == 32);
#endif
    CHECK(allocate(string_type, size));
    CHECK(small_pool.cached_bytes == (capacity - 1) * block);
    CHECK(!allocate(string_type, SIZE_MAX) && error == &out_of_memory);
    error = nullptr;
    sweep();
    CHECK(!heap && !live_bytes && !small_pool.cached_bytes);
#if defined(WA_PROBE_WRAP)
    CHECK(allocated == released && !null_releases);
    const unsigned previous = released;
    Ref rectangular = new_rectangular(string_type, sizeof(uint32_t), {3, 4});
    CHECK(rectangular && rectangular->shape && rank_of(rectangular) == 2);
    collect();
    CHECK(released == previous + 1); // Only the separate shape buffer.
    sweep();
    CHECK(released == previous + 2 && !null_releases);
    tracking = false;
    CHECK(allocate(string_type, 0));
    collect();
    CHECK(allocate(string_type, 3));
    fail_next = 1;
    CHECK(allocate(string_type, 4096) && !error && !small_pool.cached_bytes);
    fail_next = 2;
    CHECK(!allocate(string_type, 4096) && error == &out_of_memory && !fail_next);
    CHECK(!heap && !live_bytes && !small_pool.cached_bytes);
    error = nullptr;
    CHECK(allocate(string_type, 0));
    sweep();
#endif
#endif
#endif
#if defined(WA_PROBE_PHYSICS)
    float position = 3, speed = 2;
    int32_t tick = 0;
    for (int i = 0; i < 3; ++i) {
        CHECK(allocate(string_type, 3));
        collect();
        CHECK(windaot_Step(&position, &speed, 4, 0.5f, &tick) == 0 && tick == 101);
        CHECK(windaot_Step(&position, &speed, 0, -1, &tick) == 1 && windaot_last_error());
        windaot_reset();
        CHECK(!heap && !live_bytes && !error && !windaot_last_error());
#if defined(WA_SMALL_POOL)
        CHECK(!small_pool.cached_bytes);
#endif
    }
#endif
    std::puts("heap probe ok");
    return 0;
}
