// Compile this C++11 fixture with runtime/core/intrinsics/dn2cpp_cpu_features.cpp
// and runtime/core on the include path. Use /we4556 on MSVC and a baseline ISA.
#include <dn2cpp_core.h>
#include <dn2cpp_vectors.h>
#include <platform/dn2cpp_pal.h>
#include <isa/x86/dn2cpp_isa_x86_avx512f.h>
#include <isa/x86/dn2cpp_isa_x86_avx512f_vl.h>

// Only the detector needs the environment. Every count must be accepted.
const char* dn2cpp_pal_getenv(const char* name)
{
#ifdef _MSC_VER
    static char buffer[32768];
    size_t size;
    return getenv_s(&size, buffer, sizeof(buffer), name) == 0 && size ? buffer : nullptr;
#else
    return std::getenv(name);
#endif
}
[[noreturn]] void dn2cpp_throw_argument_out_of_range() { std::abort(); }
[[noreturn]] void dn2cpp_throw_platform_not_supported(const char*) { std::abort(); }

static int index32(unsigned count)
{
    DN2CPP_ISA_IMM_WRAP_SWITCH(32, count, DN2CPP_IMM);
}

static int index64(unsigned count)
{
    DN2CPP_ISA_IMM_WRAP_SWITCH(64, count, DN2CPP_IMM);
}

template<class T, int N>
static bool check(Dn2CppVec<N> (*left)(const Dn2CppVec<N>&, uint8_t),
                  Dn2CppVec<N> (*right)(const Dn2CppVec<N>&, uint8_t))
{
    const unsigned width = 8 * sizeof(T);
    Dn2CppVec<N> input;
    for (int i = 0; i < N; ++i)
        input.b[i] = static_cast<uint8_t>(0x95 + i * 37);
    for (unsigned count = 0; count <= 255; ++count)
    {
        const auto l = left(input, static_cast<uint8_t>(count));
        const auto r = right(input, static_cast<uint8_t>(count));
        for (int i = 0; i < N; i += sizeof(T))
        {
            T value;
            std::memcpy(&value, input.b + i, sizeof(T));
            const unsigned n = count % width;
            const T a = n == 0 ? value : (value << n) | (value >> (width - n));
            const T b = n == 0 ? value : (value >> n) | (value << (width - n));
            if (std::memcmp(l.b + i, &a, sizeof(T)) || std::memcmp(r.b + i, &b, sizeof(T)))
                return false;
        }
    }
    return true;
}

#define CHECK_ROTATE(prefix, suffix, T) \
    if (!check<T>(prefix##rotateleft_##suffix##_u8, prefix##rotateright_##suffix##_u8)) return 2

#define CHECK_WIDTH(prefix, width) \
    CHECK_ROTATE(prefix, width##i32, uint32_t); \
    CHECK_ROTATE(prefix, width##u32, uint32_t); \
    CHECK_ROTATE(prefix, width##i64, uint64_t); \
    CHECK_ROTATE(prefix, width##u64, uint64_t)

int main()
{
    // The switch itself runs on machines that cannot execute the instructions.
    for (int i = 0; i <= 255; ++i)
        if (index32(i) != i % 32 || index64(i) != i % 64)
            return 1;
    std::puts("Immediate dispatch passed");
    if (DN2CPP_ISA_X86_Avx512F)
    {
        CHECK_WIDTH(dn2cpp_isa_x86_avx512f_, v512);
        std::puts("AVX512F rotates passed");
    }
    if (DN2CPP_ISA_X86_Avx512F_VL)
    {
        CHECK_WIDTH(dn2cpp_isa_x86_avx512f_vl_, v128);
        CHECK_WIDTH(dn2cpp_isa_x86_avx512f_vl_, v256);
        std::puts("AVX512F.VL rotates passed");
    }
}
