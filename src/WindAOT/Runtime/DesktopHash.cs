namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopHash = """
        struct Sha256 : Resource {
            BCRYPT_ALG_HANDLE algorithm;
            BCRYPT_HASH_HANDLE hash;
            Sha256() : algorithm(nullptr), hash(nullptr) {
                if (BCryptOpenAlgorithmProvider(&algorithm, BCRYPT_SHA256_ALGORITHM, nullptr, 0) < 0) raise(E_InvalidOperationException);
                else start();
            }
            void start() {
                if (hash) BCryptDestroyHash(hash);
                hash = nullptr;
                if (BCryptCreateHash(algorithm, &hash, nullptr, 0, nullptr, 0, 0) < 0) raise(E_InvalidOperationException);
            }
            void append(byte* bytes, uint32_t len) {
                if (len && BCryptHashData(hash, bytes, len, 0) < 0) raise(E_InvalidOperationException);
            }
            uint32_t finish(byte* target, uint32_t len, bool again) {
                if (len < 32) { raise(E_ArgumentException); return 0; }
                if (BCryptFinishHash(hash, target, 32, 0) < 0) { raise(E_InvalidOperationException); return 0; }
                if (again) start();
                return 32;
            }
            ~Sha256() {
                if (hash) BCryptDestroyHash(hash);
                if (algorithm) BCryptCloseAlgorithmProvider(algorithm, 0);
            }
        };
        static Ref hash_new(uint32_t type, Ref algorithm) {
            if (wide(algorithm) != L"SHA256") { raise(E_NotSupportedException); return nullptr; }
            Ref r = allocate(type, 0);
            if (r) set_resource(r, new Sha256());
            return r;
        }
        static void hash_append(Ref r, byte* bytes, uint32_t len) {
            auto sha = resource<Sha256>(r);
            if (!sha) raise(E_ObjectDisposedException);
            else sha->append(bytes, len);
        }
        static bool hash_try(Ref r, const byte* dest, byte* count) {
            auto sha = resource<Sha256>(r);
            store<uint32_t>(count, 0);
            if (!sha) { raise(E_ObjectDisposedException); return false; }
            if (span_length(dest) < 32) return false;
            store(count, sha->finish(span_ptr(dest), span_length(dest), true));
            return !error;
        }
        static Ref hash_finish(Ref r, uint32_t type) {
            auto sha = resource<Sha256>(r);
            if (!sha) { raise(E_ObjectDisposedException); return nullptr; }
            byte bytes[32];
            sha->finish(bytes, 32, true);
            return error ? nullptr : raw_bytes(bytes, 32, type);
        }
        static uint32_t hash256(const byte* source, byte* dest, uint32_t size) {
            Sha256 sha;
            if (!error) sha.append(span_ptr(source), span_length(source));
            return error ? 0 : sha.finish(dest, size, false);
        }
        static Ref hash_array(const byte* source, uint32_t type) {
            byte bytes[32];
            return hash256(source, bytes, 32) ? raw_bytes(bytes, 32, type) : nullptr;
        }
        static void random_bytes(byte* buffer, uint32_t length) {
            if (length && BCryptGenRandom(nullptr, buffer, length, BCRYPT_USE_SYSTEM_PREFERRED_RNG) < 0)
                raise(E_InvalidOperationException);
        }
        static uint64_t random_less_than(uint64_t bound) {
            if (bound < 2) return 0;
            uint64_t value, threshold = (0ull - bound) % bound;
            do {
                if (BCryptGenRandom(nullptr, addr(value), sizeof(value), BCRYPT_USE_SYSTEM_PREFERRED_RNG) < 0) {
                    raise(E_InvalidOperationException); return 0;
                }
            } while (value < threshold);
            return value % bound;
        }
        """;
}
