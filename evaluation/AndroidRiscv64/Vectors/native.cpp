// Keep the mask oracle and all its cases shared with the portable SIMD suite.
#include <dn2cpp.h>
#include <dn2cpp_vectors.h>
#include <cstdio>
#include <cstdlib>

#if !defined(DN2CPP_USE_HIGHWAY) || HWY_TARGET == HWY_SCALAR || HWY_TARGET == HWY_EMU128
#error This test requires a native Highway SIMD target
#elif defined(__ANDROID__)
#if !defined(__riscv_vector) || HWY_TARGET != HWY_RVV || !HWY_HAVE_SCALABLE
#error The Android test must exercise scalable RVV
#endif
#elif HWY_HAVE_SCALABLE
#error The host control must exercise fixed-width SIMD
#endif

#define main run_vector_masks
#include "../../VectorMasks/native.cpp"
#undef main

int main(int argc, char** argv)
{
    namespace hn = hwy::HWY_NAMESPACE;
    const size_t bits = 8 * hn::Lanes(hn::ScalableTag<uint8_t>());
    std::printf("Highway=%s bits=%zu scalable=%d\n",
                hwy::TargetName(HWY_TARGET), bits, HWY_HAVE_SCALABLE);
    if (argc != 2 || std::strtoul(argv[1], nullptr, 10) != bits) {
        std::fprintf(stderr, "Expected the actual SIMD width in bits as the argument\n");
        return 2;
    }
    return run_vector_masks();
}
