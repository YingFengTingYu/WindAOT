namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string Collections = """
        static uint32_t integer_hash(uint64_t bits) {
            uint32_t x = uint32_t(bits) ^ uint32_t(bits >> 32);
            return (x ^ (x >> 16)) * 0x9e3779b1u;
        }
        static uint32_t text_hash(Ref text) {
            uint32_t h = 0;
            for (uint32_t i = 0; i < text->length; ++i) h = h * 31u + char_at(text, i);
            return h;
        }
        // A list owns a traced array followed by a count and a mutation version.
        static Ref items(Ref list) { return load<Ref>(data(list)); }
        static uint32_t list_size(Ref list) { return load<uint32_t>(data(list) + sizeof(Ref)); }
        static uint32_t list_version(Ref list) { return load<uint32_t>(data(list) + sizeof(Ref) + 4); }
        static void resize_list(Ref list, uint32_t n) {
            store<uint32_t>(data(list) + sizeof(Ref), n);
            store<uint32_t>(data(list) + sizeof(Ref) + 4, list_version(list) + 1u);
        }
        static void configure_list(Ref list, uint32_t capacity, uint32_t type, size_t width) {
            if (capacity > INT32_MAX) { raise(E_ArgumentOutOfRangeException); return; }
            Ref array = new_array(type, capacity, width);
            if (!error) store<Ref>(data(list), array);
        }
        static uint32_t reserve_list(Ref list, uint32_t wanted, size_t width) {
            Ref old = items(list);
            if (wanted > INT32_MAX) { raise(E_ArgumentOutOfRangeException); return 0; }
            if (wanted <= old->length) return old->length;
            uint32_t capacity = old->length == 0 ? 4 : old->length * 2;
            if (capacity < wanted || capacity > INT32_MAX) capacity = wanted;
            Ref array = new_array(old->type, capacity, width);
            if (!array) return 0;
            std::memcpy(data(array), data(old), list_size(list) * width);
            store<Ref>(data(list), array);
            return capacity;
        }
        template<class T> static void insert_item(Ref list, uint32_t index, T value) {
            const uint32_t n = list_size(list);
            if (index > n) { raise(E_ArgumentOutOfRangeException); return; }
            reserve_list(list, n + 1, sizeof(T));
            if (error) return;
            byte* p = data(items(list)) + index * sizeof(T);
            if (index < n) std::memmove(p + sizeof(T), p, (n - index) * sizeof(T));
            store<T>(p, value);
            resize_list(list, n + 1);
        }
        static void remove_item(Ref list, uint32_t index, size_t width) {
            uint32_t n = list_size(list);
            if (index >= n) { raise(E_ArgumentOutOfRangeException); return; }
            byte* p = data(items(list)) + index * width;
            if (index < n - 1) std::memmove(p, p + width, (n - index - 1) * width);
            std::memset(data(items(list)) + (n - 1) * width, 0, width);
            resize_list(list, n - 1);
        }
        static Ref list_to_array(Ref list, size_t width) {
            Ref r = new_array(items(list)->type, list_size(list), width);
            if (r) std::memcpy(data(r), data(items(list)), r->bytes);
            return r;
        }
        static void clear_list(Ref list) {
            Ref array = items(list);
            std::memset(data(array), 0, array->bytes);
            resize_list(list, 0);
        }
        static bool list_next(byte* iter, size_t offset, size_t width) {
            Ref list = load<Ref>(iter);
            if (!list) { raise(E_NullReferenceException); return false; }
            uint32_t index = load<uint32_t>(iter + sizeof(Ref));
            if (list_version(list) != load<uint32_t>(iter + sizeof(Ref) + 4)) {
                raise(E_InvalidOperationException); return false;
            }
            if (index >= list_size(list)) {
                std::memset(iter + offset, 0, width);
                return false;
            }
            std::memcpy(iter + offset, data(items(list)) + index * width, width);
            store<uint32_t>(iter + sizeof(Ref), index + 1);
            return true;
        }
        """;
}
