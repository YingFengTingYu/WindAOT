// The test only links these images. Taking addresses creates real IAT entries.
#define WINVER 0x0A00
#define _WIN32_WINNT 0x0A00
#ifdef ASYNC_IMPORTS
#include <winsock2.h>
#include <ws2tcpip.h>
#include <iphlpapi.h>
#endif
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
#elif defined(LEGACY_IMPORTS)
    FARPROC volatile target = (FARPROC)CreateMutexExW;
    target = (FARPROC)CreateSemaphoreExW;
    target = (FARPROC)QueryFullProcessImageNameW;
    target = (FARPROC)AddMandatoryAce;
    target = (FARPROC)BCryptDuplicateHash;
    target = (FARPROC)InitializeProcThreadAttributeList;
    target = (FARPROC)EnumCalendarInfoExEx;
    target = (FARPROC)ResolveLocaleName;
    target = (FARPROC)CoGetApartmentType;
    target = (FARPROC)CreateThreadpoolWork;
    target = (FARPROC)GetLogicalProcessorInformation;
#elif defined(ASYNC_IMPORTS)
    FARPROC volatile target = (FARPROC)GetAddrInfoExCancel;
    target = (FARPROC)FreeAddrInfoExW;
    target = (FARPROC)BCryptKeyDerivation;
    target = (FARPROC)SetThreadpoolWait;
    target = (FARPROC)SetFileCompletionNotificationModes;
    target = (FARPROC)ConvertInterfaceLuidToIndex;
#elif defined(PRIVATE_IMPORTS)
    FARPROC volatile target = (FARPROC)BCryptHash;
    target = (FARPROC)ByOrdinal;
#endif
    return 0;
}
