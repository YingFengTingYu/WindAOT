namespace WindAOT;

internal static partial class RuntimeText
{
    private const string GcStats = """
        #if defined(WA_GC_STATS)
        // Plain 64-bit counters also work on 32-bit targets. Windows mutates them
        // only while holding heap_gate. Portable execution is single-threaded.
        using GcCounter = unsigned long long;
        static GcCounter gc_timestamp_ns() {
            using namespace std::chrono;
            return GcCounter(duration_cast<nanoseconds>(steady_clock::now().time_since_epoch()).count());
        }
        struct GcDistribution {
            // Inclusive bounds of 125 ns, 250 ns, ... 4.194304 s, then overflow.
            static constexpr size_t bins = 27;
            static constexpr GcCounter first_ns = 125;
            GcCounter count, total_ns, max_ns, histogram[bins];
            void record(GcCounter ns) {
                ++count;
                total_ns += ns;
                if (ns > max_ns) max_ns = ns;
                size_t i = 0;
                while (i + 1 < bins && ns > (first_ns << i)) ++i;
                ++histogram[i];
            }
        };
        struct GcStats {
            GcCounter allocations, allocated_bytes, freed_objects;
            GcCounter peak_heap_bytes, peak_live_bytes;
            GcCounter pool_reuses, peak_pool_cached_bytes, post_gc_pool_bytes_sum;
            GcCounter roots_ns, trace_ns, sweep_ns;
            GcCounter frames, root_slots, marked_objects;
            GcCounter interior_roots, interior_batches, interior_skipped_batches;
            GcCounter interior_scanned_objects, interior_hits, interior_ns;
            GcCounter heap_lock_yields;
            GcDistribution pauses, heap_locks;
        };
        WA_STATE GcStats gc_stats WA_INIT({});
        #if !defined(WA_PART)
        static void gc_field(const char* key, GcCounter value) {
            std::fprintf(stderr, ",\"%s\":%llu", key, value);
        }
        static void gc_histogram(const char* key, const GcDistribution& d) {
            std::fprintf(stderr, ",\"%s\":[", key);
            for (size_t i = 0; i < d.bins; ++i)
                std::fprintf(stderr, "%s%llu", i ? "," : "", d.histogram[i]);
            std::fputc(']', stderr);
        }
        static void report_gc_stats() {
            const GcStats& s = gc_stats;
            std::fputs("[WindAOT-gc] {\"version\":1", stderr);
            gc_field("object_header_bytes", sizeof(Object));
            gc_field("allocations", s.allocations);
            gc_field("allocated_bytes", s.allocated_bytes);
            gc_field("freed_objects", s.freed_objects);
            gc_field("heap_bytes", live_bytes);
            gc_field("peak_heap_bytes", s.peak_heap_bytes);
            gc_field("peak_live_bytes", s.peak_live_bytes);
        #if defined(WA_SMALL_POOL)
            gc_field("pool_limit_bytes", SmallPool::byte_limit);
            gc_field("pool_cached_bytes", small_pool.cached_bytes);
        #else
            gc_field("pool_limit_bytes", 0);
            gc_field("pool_cached_bytes", 0);
        #endif
            gc_field("pool_reuses", s.pool_reuses);
            gc_field("peak_pool_cached_bytes", s.peak_pool_cached_bytes);
            gc_field("post_gc_pool_bytes_sum", s.post_gc_pool_bytes_sum);
            gc_field("histogram_first_ns", GcDistribution::first_ns);
            gc_field("collections", s.pauses.count);
            gc_field("pause_ns", s.pauses.total_ns);
            gc_field("max_pause_ns", s.pauses.max_ns);
            gc_histogram("pause_histogram", s.pauses);
            gc_field("roots_ns", s.roots_ns);
            gc_field("trace_ns", s.trace_ns);
            gc_field("sweep_ns", s.sweep_ns);
            gc_field("frames", s.frames);
            gc_field("root_slots", s.root_slots);
            gc_field("marked_objects", s.marked_objects);
            gc_field("interior_roots", s.interior_roots);
            gc_field("interior_batches", s.interior_batches);
            gc_field("interior_skipped_batches", s.interior_skipped_batches);
            gc_field("interior_scanned_objects", s.interior_scanned_objects);
            gc_field("interior_hits", s.interior_hits);
            gc_field("interior_ns", s.interior_ns);
            gc_field("heap_lock_acquires", s.heap_locks.count);
            gc_field("heap_lock_wait_ns", s.heap_locks.total_ns);
            gc_field("max_heap_lock_wait_ns", s.heap_locks.max_ns);
            gc_histogram("heap_lock_wait_histogram", s.heap_locks);
            gc_field("heap_lock_yields", s.heap_lock_yields);
            std::fputs("}\n", stderr);
            std::fflush(stderr);
        }
        #endif
        #endif
        """;
}
