// Compile against an unsplit generated executable, without running its entry.
#define main managed_program_main
#define wmain managed_program_wmain
#include "program.cpp"
#undef wmain
#undef main

#if !defined(WA_GC_STATS)
#error "Build this probe with WINDAOT_GC_STATS=1"
#endif

#define CHECK(expr) do { if (!(expr)) { \
    std::fprintf(stderr, "Heap probe failed at line %d: %s\n", __LINE__, #expr); \
    return 1; \
} } while (false)

int main() {
    using namespace wa;
#if defined(WA_WINDOWS)
    ManagedExecution execution;
#endif
    CHECK(check_target());
    CHECK(!heap && !pending && !error && live_bytes == 0);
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
        collect();
        CHECK(!heap && !pending && live_bytes == 0);
#if defined(WA_INTERIOR_RANGE)
        CHECK(heap_low == UINTPTR_MAX && heap_high == 0);
#endif
    }
    sweep();
    std::puts("heap probe ok");
    return 0;
}
