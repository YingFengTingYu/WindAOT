namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string CoreOps = """
        static Ref shared_instance(Ref& cache, uint32_t type, uint32_t tag = 0) {
            if (!cache) cache = allocate(type, 0, tag);
            return cache;
        }
        static Ref object_copy(Ref source) {
            if (!source) { raise(E_NullReferenceException); return nullptr; }
            Ref copy = allocate(source->type, source->bytes, source->length);
            if (!copy) return nullptr;
            if (source->bytes) std::memcpy(data(copy), data(source), source->bytes);
            if (source->shape) {
                size_t bytes = sizeof(uint32_t) * (1u + rank_of(source));
                copy->shape = static_cast<uint32_t*>(std::malloc(bytes));
                if (!copy->shape) { error = &out_of_memory; return nullptr; }
                std::memcpy(copy->shape, source->shape, bytes);
            }
            return copy;
        }
        static bool reference_equal(Ref left, Ref right) {
            if (left == right) return true;
            if (!left || !right || left->type != right->type) return false;
            return left->type == string_type && string_equal(left, right);
        }
        static uint16_t folded(uint16_t c) {
            if (c < 128) return c >= 'a' && c <= 'z' ? uint16_t(c - 32) : c;
        #if defined(_WIN32) && defined(WA_WINDOWS)
            wchar_t input = wchar_t(c), output = input;
            LCMapStringEx(LOCALE_NAME_INVARIANT, LCMAP_UPPERCASE, &input, 1, &output, 1, nullptr, nullptr, 0);
            return uint16_t(output);
        #else
            return c;
        #endif
        }
        static int32_t compare_text(Ref a, Ref b, bool ignore_case = false) {
            if (a == b) return 0;
            if (!a || !b) return !a ? -1 : 1;
            for (uint32_t i = 0; i < a->length && i < b->length; ++i) {
                uint16_t x = char_at(a, i), y = char_at(b, i);
                if (ignore_case) { x = folded(x); y = folded(y); }
                if (x != y) return int32_t(x) - int32_t(y);
            }
            return int32_t(a->length) - int32_t(b->length);
        }
        static uint32_t key_text_hash(Ref text, bool ignore_case = false) {
            if (!text) return 0;
            if (!ignore_case) return text_hash(text);
            uint32_t h = 0;
            for (uint32_t i = 0; i < text->length; ++i) h = h * 31u + folded(char_at(text, i));
            return h;
        }
        static uint32_t span_text_hash(const byte* view, bool ignore_case) {
            const byte* p = span_ptr(view);
            uint32_t h = 0;
            for (uint32_t i = 0; i < span_length(view); ++i) {
                uint16_t unit = load<uint16_t>(p + size_t(i) * 2);
                h = h * 31u + (ignore_case ? folded(unit) : unit);
            }
            return h;
        }
        template<class T> static bool scalar_equal(T a, T b) { return a == b; }
        template<> inline bool scalar_equal(float a, float b) { return a == b || (std::isnan(a) && std::isnan(b)); }
        template<> inline bool scalar_equal(double a, double b) { return a == b || (std::isnan(a) && std::isnan(b)); }
        template<class F> static uint32_t decimal_hash(F x) {
            if (x == 0) return 0;
            if (std::isnan(x)) return 0x7fc00000;
            return integer_hash(sizeof(F) == 4 ? uint64_t(load<uint32_t>(&x)) : load<uint64_t>(&x));
        }
        static int32_t object_order(Ref a, Ref b) {
            if (a == b) return 0;
            if (!a || !b) return !a ? -1 : 1;
            if (a->type == string_type && b->type == string_type) return compare_text(a, b);
            raise(E_ArgumentException);
            return 0;
        }
        template<class T> static int32_t scalar_order(T a, T b) {
            return a < b ? -1 : a > b ? 1 : (a == b ? 0 : (a == a ? 1 : b == b ? -1 : 0));
        }
        static Ref type_simple_name(uint32_t id) {
            const char* name = type_name(id);
            const char* simple = name;
            for (const char* p = name; *p && *p != '<'; ++p) if (*p == '.' || *p == '/') simple = p + 1;
            return text_from_utf8(simple);
        }
        """;
}
