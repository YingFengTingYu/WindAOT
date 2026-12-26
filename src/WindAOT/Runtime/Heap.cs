namespace WindAOT;

internal static partial class RuntimeText
{
    // Target-side support code is emitted with the program. No PE reader, IL stream or VM dispatch.
    internal const string Heap = $$"""
        using byte = unsigned char;
        struct Object;
        using Ref = Object*;

        template<class T> static inline T load(const void* p) {
            T value;
            std::memcpy(&value, p, sizeof(T));
            return value;
        }
        template<class T> static inline void store(void* p, T value) {
            std::memcpy(p, &value, sizeof(T));
        }
        template<class T> static inline byte* addr(T& x) {
            return reinterpret_cast<byte*>(&x);
        }
        #if defined(WA_WINDOWS)
        #define WA_LOCAL thread_local
        struct Attachment;
        static void destroy_native(Ref);
        static void mark_native(Ref);
        struct InteriorRoots;
        static void trace_threads(InteriorRoots&);
        static void mark_handles();
        static void mark_dependents();
        static void prune_weak();
        static void queue_finalizers();
        static void run_finalizers();
        #else
        #define WA_LOCAL
        #endif
        struct Object {
            Ref next;
            Ref pending;
            size_t bytes;
            uint32_t type;
            uint32_t length;
            uint32_t* shape;
            bool marked;
        #if defined(WA_WINDOWS)
            Attachment* attachment;
        #endif
        };
        static inline byte* data(Ref r) { return reinterpret_cast<byte*>(r + 1); }
        WA_STATE Ref heap WA_INIT(nullptr), pending WA_INIT(nullptr);
        WA_STATE WA_LOCAL Ref error WA_INIT(nullptr);
        WA_STATE uint32_t collection_count WA_INIT(0);
        WA_STATE Object out_of_memory WA_INIT({nullptr, nullptr, 0, E_OutOfMemoryException, 0, nullptr, false});
        WA_STATE size_t live_bytes WA_INIT(0);
        WA_STATE size_t next_collection WA_INIT(64 * 1024);
        #if defined(WA_COUNT_THREAD_ALLOCATIONS)
        WA_STATE WA_LOCAL uint64_t thread_allocated_bytes WA_INIT(0);
        #endif
        #if defined(WA_COUNT_TOTAL_ALLOCATIONS)
        WA_STATE uint64_t total_allocated_bytes WA_INIT(0);
        #endif
        #if defined(WINDAOT_INTERIOR_RANGE) && WINDAOT_INTERIOR_RANGE
        #define WA_INTERIOR_RANGE 1
        // Conservative inclusive bounds. Holes and freed blocks can only cost
        // an extra scan. Reset on an empty heap, including windaot_reset().
        WA_STATE uintptr_t heap_low WA_INIT(UINTPTR_MAX), heap_high WA_INIT(0);
        #endif
        WA_API void trace_object(Ref);
        WA_API void trace_globals();
        WA_API bool instance(uint32_t actual, uint32_t expected);
        WA_API const char* type_name(uint32_t id);

        {{SmallPool}}

        {{GcStats}}

        struct Root { const void* slot; bool interior; };
        struct Frame {
            static WA_LOCAL Frame* top;
            Frame* prev;
            const Root* slots;
            size_t count;
            template<size_t N> explicit Frame(const Root (&roots)[N])
                : prev(top), slots(roots), count(N) { top = this; }
            ~Frame() { top = prev; }
            Frame(const Frame&) = delete;
            Frame& operator=(const Frame&) = delete;
        };
        #if !defined(WA_PART)
        WA_LOCAL Frame* Frame::top = nullptr;
        #endif

        static void mark(Ref obj) {
            if (!obj || obj->marked || obj == &out_of_memory) return;
            obj->marked = true;
            obj->pending = pending;
            pending = obj;
        }
        // Scan the heap once per batch of managed byrefs. Bounded storage keeps
        // collection independent of successful dynamic allocation, even on OOM.
        struct InteriorRoots {
            static constexpr size_t capacity = 256;
            uintptr_t items[capacity];
            size_t count;
            InteriorRoots() : count(0) {}
            void add(const byte* ptr) {
                if (!ptr) return;
                items[count++] = reinterpret_cast<uintptr_t>(ptr);
                if (count == capacity) flush();
            }
            void flush() {
                if (!count) return;
        #if defined(WA_GC_STATS)
                const GcCounter start = gc_timestamp_ns();
                ++gc_stats.interior_batches;
                gc_stats.interior_roots += count;
        #endif
                std::sort(items, items + count);
                const uintptr_t low = items[0], high = items[count-1];
                Ref first = heap;
        #if defined(WA_INTERIOR_RANGE)
                // Stack and static addresses can straddle the heap. In that case
                // test the first candidate at or above its lower bound.
                const uintptr_t* candidate = std::lower_bound(items, items + count, heap_low);
                if (candidate == items + count || *candidate > heap_high) first = nullptr;
        #endif
        #if defined(WA_GC_STATS)
                // A non-skipped batch walks all objects, including marked ones.
                if (first) gc_stats.interior_scanned_objects += gc_stats.allocations - gc_stats.freed_objects;
                else if (heap) ++gc_stats.interior_skipped_batches;
        #endif
                for (Ref r = first; r; r = r->next) {
                    if (r->marked) continue;
                    const uintptr_t base = reinterpret_cast<uintptr_t>(data(r));
                    if (base > high || (low > base && low - base > r->bytes)) continue;
                    const uintptr_t* it = std::lower_bound(items, items + count, base);
                    // A span can legally start just past the last element.
                    if (it != items + count && *it - base <= r->bytes) {
        #if defined(WA_GC_STATS)
                        ++gc_stats.interior_hits;
        #endif
                        mark(r);
                    }
                }
                count = 0;
        #if defined(WA_GC_STATS)
                gc_stats.interior_ns += gc_timestamp_ns() - start;
        #endif
            }
        };
        #if defined(WA_SMALL_POOL)
        static void sweep(bool recycle = false) {
        #else
        static void sweep() {
        #endif
            Ref* link = &heap;
            while (*link) {
                Ref r = *link;
                if (r->marked) {
                    r->marked = false;
                    link = &r->next;
                } else {
                    *link = r->next;
                    const size_t payload = r->bytes;
                    live_bytes -= sizeof(Object) + payload;
        #if defined(WA_GC_STATS)
                    ++gc_stats.freed_objects;
        #endif
        #if defined(WA_WINDOWS)
                    destroy_native(r);
        #endif
                    if (r->shape) std::free(r->shape);
                    r->~Object();
        #if defined(WA_SMALL_POOL)
                    if (recycle && small_pool.put(r, payload)) continue;
        #endif
                    std::free(r);
                }
            }
        #if defined(WA_INTERIOR_RANGE)
            if (!heap) { heap_low = UINTPTR_MAX; heap_high = 0; }
        #endif
        #if defined(WA_SMALL_POOL)
            // Direct sweep() calls are program teardown or windaot_reset().
            if (!recycle) small_pool.clear();
        #endif
        }
        static void trace_frames(Frame* frame, InteriorRoots& interiors) {
            for (Frame* f = frame; f; f = f->prev) {
        #if defined(WA_GC_STATS)
                ++gc_stats.frames;
                gc_stats.root_slots += f->count;
        #endif
                for (size_t i = 0; i < f->count; ++i) {
                    const Root& root = f->slots[i];
                    if (root.interior) interiors.add(load<byte*>(root.slot));
                    else mark(load<Ref>(root.slot));
                }
            }
        }
        static void collect() {
        #if defined(WA_GC_STATS)
            const GcCounter start = gc_timestamp_ns();
        #endif
            ++collection_count;
            InteriorRoots interiors;
            mark(error);
            trace_globals();
        #if defined(WA_WINDOWS)
            trace_threads(interiors);
            mark_handles();
        #else
            trace_frames(Frame::top, interiors);
        #endif
            interiors.flush();
        #if defined(WA_GC_STATS)
            const GcCounter roots_end = gc_timestamp_ns();
        #endif
        #if defined(WA_WINDOWS)
            for (int pass = 0; pass < 2; ++pass) {
                if (pass) queue_finalizers();
                do {
        #endif
            while (pending) {
                Ref r = pending;
                pending = r->pending;
        #if defined(WA_GC_STATS)
                ++gc_stats.marked_objects;
        #endif
                trace_object(r);
        #if defined(WA_WINDOWS)
                mark_native(r);
        #endif
            }
        #if defined(WA_WINDOWS)
                    mark_dependents();
                } while (pending);
            }
            prune_weak();
        #endif
        #if defined(WA_GC_STATS)
            const GcCounter trace_end = gc_timestamp_ns();
        #endif
        #if defined(WA_SMALL_POOL)
            sweep(true);
        #else
            sweep();
        #endif
            next_collection = live_bytes > (SIZE_MAX - 65536) / 2 ? SIZE_MAX : 65536 + live_bytes * 2;
        #if defined(WA_GC_STATS)
            // Synchronous finalizers can release the gate or trigger another collection.
            const GcCounter finish = gc_timestamp_ns();
            gc_stats.roots_ns += roots_end - start;
            gc_stats.trace_ns += trace_end - roots_end;
            gc_stats.sweep_ns += finish - trace_end;
            gc_stats.pauses.record(finish - start);
            if (live_bytes > gc_stats.peak_live_bytes) gc_stats.peak_live_bytes = live_bytes;
        #if defined(WA_SMALL_POOL)
            gc_stats.post_gc_pool_bytes_sum += small_pool.cached_bytes;
            if (small_pool.cached_bytes > gc_stats.peak_pool_cached_bytes)
                gc_stats.peak_pool_cached_bytes = small_pool.cached_bytes;
        #endif
        #endif
        #if defined(WA_WINDOWS)
            run_finalizers();
        #endif
        }
        static Ref allocate(uint32_t type, size_t bytes, uint32_t length = 0) {
            if (bytes > SIZE_MAX - sizeof(Object)) { error = &out_of_memory; return nullptr; }
            const size_t size = sizeof(Object) + bytes;
        #if defined(WINDAOT_GC_STRESS)
            collect();
        #else
            if (live_bytes >= next_collection || size >= next_collection - live_bytes) collect();
        #endif
        #if defined(WA_SMALL_POOL)
            void* memory = small_pool.take(bytes);
            if (memory) {
                // Placement new below reinitializes the entire object header.
                if (bytes) std::memset(static_cast<byte*>(memory) + sizeof(Object), 0, bytes);
        #if defined(WA_GC_STATS)
                ++gc_stats.pool_reuses;
        #endif
            } else memory = std::calloc(1, size);
        #else
            void* memory = std::calloc(1, size);
        #endif
            if (!memory) {
        #if defined(WA_SMALL_POOL)
                small_pool.clear();
        #endif
                collect();
        #if defined(WA_SMALL_POOL)
                // Release blocks just reclaimed by this collection before retry.
                small_pool.clear();
        #endif
                memory = std::calloc(1, size);
                if (!memory) { error = &out_of_memory; return nullptr; }
            }
            Ref r = new(memory) Object{heap, nullptr, bytes, type, length, nullptr, false};
            live_bytes += size;
            heap = r;
            // Count logical managed allocations, including reused storage.
            // Neither sweep nor a full collection subtracts from these totals.
        #if defined(WA_COUNT_THREAD_ALLOCATIONS)
            thread_allocated_bytes += size;
        #endif
        #if defined(WA_COUNT_TOTAL_ALLOCATIONS)
            total_allocated_bytes += size;
        #endif
        #if defined(WA_INTERIOR_RANGE)
            const uintptr_t base = reinterpret_cast<uintptr_t>(data(r));
            const uintptr_t end = bytes > UINTPTR_MAX - base ? UINTPTR_MAX : base + bytes;
            if (base < heap_low) heap_low = base;
            if (end > heap_high) heap_high = end;
        #endif
        #if defined(WA_GC_STATS)
            ++gc_stats.allocations;
            gc_stats.allocated_bytes += size;
            if (live_bytes > gc_stats.peak_heap_bytes) gc_stats.peak_heap_bytes = live_bytes;
        #endif
            return r;
        }
        static void raise(uint32_t type) {
            Ref r = allocate(type, 2*sizeof(Ref));
            if (r) error = r;
        }
        static Ref new_array(uint32_t type, uintptr_t count, size_t stride) {
            if (count > INT32_MAX) { raise(E_OverflowException); return nullptr; }
            if (count && stride > SIZE_MAX / count) { error = &out_of_memory; return nullptr; }
            return allocate(type, count * stride, uint32_t(count));
        }
        static uint32_t rank_of(Ref r) { return r->shape ? r->shape[0] : 1u; }
        static uint32_t dimension_of(Ref r, uint32_t index) { return r->shape ? r->shape[index + 1] : r->length; }
        static Ref new_rectangular(uint32_t type, size_t width, std::initializer_list<uint32_t> dimensions) {
            uint32_t n = 1;
            for (auto d : dimensions) {
                if (d > INT32_MAX) { raise(E_OverflowException); return nullptr; }
                if (d && n > INT32_MAX / d) { error = &out_of_memory; return nullptr; }
                n *= d;
            }
            Ref r = new_array(type, n, width);
            if (!r) return nullptr;
            r->shape = static_cast<uint32_t*>(std::malloc(sizeof(uint32_t) * (dimensions.size() + 1)));
            if (!r->shape) { error = &out_of_memory; return nullptr; }
            r->shape[0] = uint32_t(dimensions.size());
            std::memcpy(r->shape + 1, dimensions.begin(), dimensions.size() * sizeof(uint32_t));
            return r;
        }
        static uint32_t rectangular_index(Ref r, std::initializer_list<uint32_t> indices) {
            uint32_t k = 0, result = 0;
            for (auto index : indices) {
                uint32_t d = dimension_of(r, k++);
                if (index >= d) { raise(E_IndexOutOfRangeException); return 0; }
                result = result * d + index;
            }
            return result;
        }
        static void fill_rva(Ref arr, const byte* bytes, size_t size, size_t width) {
            if (!arr) { raise(E_ArgumentNullException); return; }
            if (size < arr->bytes) { raise(E_ArgumentException); return; }
            if (target_little_endian || width == 1) {
                std::memcpy(data(arr), bytes, arr->bytes);
            } else {
                for (size_t i = 0; i < arr->bytes; i += width)
                    for (size_t k = 0; k < width; ++k) data(arr)[i + k] = bytes[i + width - 1 - k];
            }
        }
        static inline bool check_target() {
            const uint16_t probe = 1;
            return (load<byte>(&probe) == 1) == target_little_endian;
        }
        """;
}
