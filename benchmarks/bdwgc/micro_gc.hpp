// Included inside namespace wa in the *copy* of wind_rt.hpp, for frozen Micro only.
#if !defined(WA_WINDOWS) || !defined(_M_X64) || defined(_M_ARM64EC) || defined(WA_PART) || \
    defined(GC_THREADS) || defined(WINDAOT_DIAGNOSTICS) || defined(WINDAOT_GC_STRESS)
#error "This experiment requires the single-threaded Windows x64 Micro configuration"
#endif
static_assert(sizeof(void*) == 8 && sizeof(Object) == 56, "Unexpected Micro object layout");

static void micro_require(bool ok) {
    if (!ok) {
        std::fputs("Unsupported Micro BDWGC configuration\n", stderr);
        std::exit(125);
    }
}

#if defined(WA_GC_STATS)
static GcCounter micro_start_ns, micro_explicit;
static GC_prof_stats_s micro_initial;

static void GC_CALLBACK micro_event(GC_EventType event) {
    if (event == GC_EVENT_START) micro_start_ns = gc_timestamp_ns();
    if (event == GC_EVENT_END) gc_stats.pauses.record(gc_timestamp_ns() - micro_start_ns);
}

static void report_gc_stats() {
    GC_prof_stats_s p{};
    micro_require(!heap && !pending && GC_get_prof_stats(&p, sizeof(p)) == sizeof(p));
    micro_require(!p.markers_m1 && p.gc_no - micro_initial.gc_no == gc_stats.pauses.count);
    std::fputs("[WindAOT-gc] {\"version\":1,\"collector\":\"BDWGC-8.2.8\"", stderr);
    gc_field("object_header_bytes", sizeof(Object));
    gc_field("allocations", gc_stats.allocations);
    gc_field("allocated_bytes", gc_stats.allocated_bytes);
    gc_field("collections", gc_stats.pauses.count);
    gc_field("explicit_collections", micro_explicit);
    gc_field("pause_ns", gc_stats.pauses.total_ns);
    gc_field("max_pause_ns", gc_stats.pauses.max_ns);
    gc_field("interior_pointers", GC_get_all_interior_pointers());
    gc_field("bdwgc_heap_bytes", p.heapsize_full);
    gc_field("bdwgc_allocated_bytes", p.allocd_bytes_before_gc + p.bytes_allocd_since_gc
        - micro_initial.allocd_bytes_before_gc - micro_initial.bytes_allocd_since_gc);
    gc_field("bdwgc_reclaimed_bytes_approx", p.reclaimed_bytes_before_gc + p.bytes_reclaimed_since_gc
        - micro_initial.reclaimed_bytes_before_gc - micro_initial.bytes_reclaimed_since_gc);
    std::fputs("}\n", stderr);
}
#endif

static void micro_init() {
    static LONG entered;
    micro_require(InterlockedCompareExchange(&entered, 1, 0) == 0);
    GC_set_all_interior_pointers(1);
    GC_INIT();
    micro_require(GC_get_version() == 0x080208 && GC_get_all_interior_pointers() == 1
        && !GC_is_disabled() && !GC_is_incremental_mode());
#if defined(WA_GC_STATS)
    micro_require(GC_get_prof_stats(&micro_initial, sizeof(micro_initial)) == sizeof(micro_initial));
    GC_set_on_collection_event(micro_event);
#endif
}

// Includes Live's GC.Collect and the original post-report shutdown collection.
static void collect() {
#if defined(WA_GC_STATS)
    const GC_word before = GC_get_gc_no();
#endif
    GC_gcollect();
#if defined(WA_GC_STATS)
    micro_require(GC_get_gc_no() == before + 1);
    ++micro_explicit;
#endif
}

static Ref allocate(uint32_t type, size_t bytes, uint32_t length = 0) {
    if (bytes > SIZE_MAX - sizeof(Object)) { error = &out_of_memory; return nullptr; }
    const size_t size = sizeof(Object) + bytes;
    void* memory = GC_malloc(size);
    if (!memory) { error = &out_of_memory; return nullptr; }
#if defined(WA_GC_STATS)
    ++gc_stats.allocations;
    gc_stats.allocated_bytes += size;
#endif
    // GC_malloc zeroes the scanned payload. Never link objects into wa::heap.
    return new(memory) Object{nullptr, nullptr, bytes, type, length, nullptr, false};
}
