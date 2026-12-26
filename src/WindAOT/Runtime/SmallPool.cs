namespace WindAOT;

internal static partial class RuntimeText
{
    private const string SmallPool = """
        // Match the CMake default for direct compiler invocations. Embedded
        // targets have to opt in to the additional cached memory explicitly.
        #if defined(WA_WINDOWS) && !defined(WINDAOT_SMALL_POOL)
        #define WINDAOT_SMALL_POOL 1
        #endif
        // Keep the system allocator's red zones and quarantine in ASan builds.
        #if defined(WINDAOT_SMALL_POOL) && WINDAOT_SMALL_POOL && !defined(__SANITIZE_ADDRESS__)
        #define WA_SMALL_POOL 1
        #if defined(__has_feature)
        #if __has_feature(address_sanitizer)
        #undef WA_SMALL_POOL
        #endif
        #endif
        #endif
        #if defined(WA_SMALL_POOL)
        // Exact payload sizes avoid rounding, preserve calloc alignment and allow
        // every block to be returned to the system independently under pressure.
        struct SmallPool {
            static constexpr size_t max_payload = 256;
            static constexpr size_t byte_limit = 512 * 1024;
            struct Link { Link* next; };
            static_assert(sizeof(Link) <= sizeof(Object) && alignof(Link) <= alignof(Object), "Invalid pool link");
            Link* bins[max_payload + 1];
            size_t cached_bytes;

            bool put(void* storage, size_t payload) {
                if (payload > max_payload || cached_bytes > byte_limit - sizeof(Object) - payload) return false;
                bins[payload] = new(storage) Link{bins[payload]};
                cached_bytes += sizeof(Object) + payload;
                return true;
            }
            void* take(size_t payload) {
                if (payload > max_payload) return nullptr;
                Link* block = bins[payload];
                if (!block) return nullptr;
                bins[payload] = block->next;
                cached_bytes -= sizeof(Object) + payload;
                block->~Link();
                return block;
            }
            void clear() {
                if (!cached_bytes) return;
                for (size_t i = 0; i <= max_payload; ++i)
                    while (void* block = take(i)) std::free(block);
            }
        };
        WA_STATE SmallPool small_pool WA_INIT({});
        #endif
        """;
}
