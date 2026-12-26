namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string Buffers = """
        // A span stores a native pointer and a 32-bit length. All accesses use memcpy
        // so packed fields and slices are valid even on strict-alignment hardware.
        static byte* span_ptr(const byte* span) { return load<byte*>(span); }
        static uint32_t span_length(const byte* span) { return load<uint32_t>(span + sizeof(void*)); }
        static void init_span(byte* span, byte* pointer, uint32_t length) {
            store<byte*>(span, pointer);
            store<uint32_t>(span + sizeof(void*), length);
        }
        static void slice(byte* dest, byte* base, uint32_t length, uint32_t start, uint32_t count, size_t stride) {
            if (start > length || count > length - start) { raise(E_ArgumentOutOfRangeException); return; }
            init_span(dest, start ? base + stride * start : base, count);
        }
        static void reverse_span(byte* p, size_t n, size_t width) {
            for (size_t i = 0; i < n / 2; ++i) {
                byte* left = p + i * width;
                byte* right = p + (n - 1 - i) * width;
                for (size_t k = 0; k < width; ++k) { byte t = left[k]; left[k] = right[k]; right[k] = t; }
            }
        }
        template<class T> static void fill_span(byte* span, T value) {
            byte* p = span_ptr(span);
            for (uint32_t i = 0; i < span_length(span); ++i) store<T>(p + sizeof(T) * i, value);
        }
        template<class T> static T reverse_bytes(T value) {
            T output;
            for (size_t i = 0; i < sizeof(T); ++i) addr(output)[i] = addr(value)[sizeof(T) - 1 - i];
            return output;
        }
        template<class T> static T read_ordered(const byte* ptr, bool little) {
            T value = load<T>(ptr);
            return little == target_little_endian ? value : reverse_bytes(value);
        }
        template<class T> static void write_ordered(byte* ptr, T value, bool little) {
            store<T>(ptr, little == target_little_endian ? value : reverse_bytes(value));
        }

        // CIL localloc storage lasts until method return, even in a loop. The linked
        // allocations avoid compiler extensions such as VLAs and alloca.
        struct LocalMemory {
            struct Block { Block* prev; std::max_align_t alignment; };
            Block* head;
            LocalMemory() : head(nullptr) {}
            LocalMemory(const LocalMemory&) = delete;
            LocalMemory& operator=(const LocalMemory&) = delete;
            ~LocalMemory() {
                while (head) {
                    Block* old = head;
                    head = old->prev;
                    old->~Block();
                    std::free(old);
                }
            }
            uintptr_t reserve(uintptr_t bytes) {
                if (bytes == 0) return 0;
                if (bytes > SIZE_MAX - sizeof(Block)) { error = &out_of_memory; return 0; }
                void* raw = std::calloc(1, sizeof(Block) + bytes);
                if (!raw) { error = &out_of_memory; return 0; }
                Block* block = new(raw) Block{};
                block->prev = head;
                head = block;
                return reinterpret_cast<uintptr_t>(block + 1);
            }
        };
        """;
}
