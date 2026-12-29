// The test only links these images. Taking addresses creates real IAT entries.
#define WINVER 0x0A00
#define _WIN32_WINNT 0x0A00
#include <windows.h>
#include <bcrypt.h>

#ifdef PRIVATE_IMPORTS
__declspec(dllimport) void ByOrdinal(void);
#endif

int main(void)
{
#ifdef IMPORTS
    FARPROC volatile target = (FARPROC)GetSystemTimePreciseAsFileTime;
    target = (FARPROC)WaitOnAddress;
    target = (FARPROC)BCryptHash;
#elif defined(PRIVATE_IMPORTS)
    FARPROC volatile target = (FARPROC)BCryptHash;
    target = (FARPROC)ByOrdinal;
#endif
    return 0;
}
