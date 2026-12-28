// Linux regression fixture. Add this file and -Wl,--wrap=uname to the
// generated program target. Run once with WIND_TEST_OS_MACHINE=unknown
// and once with WIND_TEST_OS_MACHINE=aarch64 on a 32-bit process.
// Only the unrecognized query should fall back to ProcessArchitecture.
#include <cstdlib>
#include <cstring>
#include <sys/utsname.h>

extern "C" int __real_uname(struct utsname*);
extern "C" int __wrap_uname(struct utsname* host)
{
    int status = __real_uname(host);
    const char* machine = std::getenv("WIND_TEST_OS_MACHINE");
    if (!status && machine && std::strlen(machine) < sizeof(host->machine))
        std::strcpy(host->machine, machine);
    return status;
}
