// Exercise the same Android entry in the host-callable shared object and the
// separate static Bionic process. Output goes to the stock POSIX streams.
#include "dn2cpp_process_architecture.h"
#include "dn2cpp_endian.h"

static_assert(DN2CPP_PROCESS_ARCHITECTURE_ID == DN2CPP_EXPERIMENTAL_ANDROID_ARCH, "wrong runtime architecture");
static_assert(sizeof(void*) == (DN2CPP_PROCESS_ARCHITECTURE_ID == 102 ? 8 : 4), "wrong ABI");
static_assert(__ANDROID_API__ == (DN2CPP_PROCESS_ARCHITECTURE_ID == 102 ? 21 : 16), "wrong API");
static_assert(!DN2CPP_BIG_ENDIAN, "requires a little-endian Android target");

constexpr bool same(const char* left, const char* right)
{
    return *left == *right && (*left == '\0' || same(left + 1, right + 1));
}

static_assert(same(DN2CPP_PROCESS_RID("android-"), DN2CPP_PROBE_RID), "wrong experimental RID");

extern "C" int windaot_main(int, char**);

extern "C" __attribute__((visibility("default"))) int historical_probe()
{
    return windaot_main(0, nullptr);
}

int main()
{
    return historical_probe();
}
