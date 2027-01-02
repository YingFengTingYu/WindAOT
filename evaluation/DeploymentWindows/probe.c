// The test only links these images. Taking addresses creates real IAT entries.
#define WINVER 0x0A00
#define _WIN32_WINNT 0x0A00
#if defined(ASYNC_IMPORTS) || defined(XP_IMPORTS) || defined(VISTA_IMPORTS)
#include <winsock2.h>
#include <ws2tcpip.h>
#include <iphlpapi.h>
#endif
#include <windows.h>
#include <bcrypt.h>
#ifdef LEGACY_IMPORTS
#include <psapi.h>
#endif

#ifdef PRIVATE_IMPORTS
__declspec(dllimport) void ByOrdinal(void);
#endif

#ifdef STATIC_TLS
__declspec(thread) int slot;
__declspec(dllexport) int touch(void) { return ++slot; }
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
    target = (FARPROC)GetFinalPathNameByHandleW;
    target = (FARPROC)AddMandatoryAce;
    target = (FARPROC)BCryptDuplicateHash;
    target = (FARPROC)InitializeProcThreadAttributeList;
    target = (FARPROC)EnumCalendarInfoExEx;
    target = (FARPROC)ResolveLocaleName;
    target = (FARPROC)CoGetApartmentType;
    target = (FARPROC)CreateThreadpoolWork;
    target = (FARPROC)GetLogicalProcessorInformation;
    target = (FARPROC)K32GetProcessMemoryInfo;
    target = (FARPROC)K32EnumProcessModulesEx;
    target = (FARPROC)K32GetModuleBaseNameW;
    target = (FARPROC)K32GetModuleFileNameExW;
    target = (FARPROC)K32GetModuleInformation;
#elif defined(XP_IMPORTS)
    FARPROC volatile target = (FARPROC)GetAddrInfoW;
    target = (FARPROC)FreeAddrInfoW;
    target = (FARPROC)GetNameInfoW;
    target = (FARPROC)WSAConnect;
    target = (FARPROC)WSAEventSelect;
    target = (FARPROC)WSAGetOverlappedResult;
    target = (FARPROC)WSAIoctl;
    target = (FARPROC)WSARecv;
    target = (FARPROC)WSASend;
    target = (FARPROC)WSASocketW;
    target = (FARPROC)LocalReAlloc;
    target = (FARPROC)OutputDebugStringW;
    target = (FARPROC)RegCreateKeyExW;
    target = (FARPROC)RegQueryInfoKeyW;
    target = (FARPROC)CoTaskMemRealloc;
#elif defined(VISTA_IMPORTS)
    FARPROC volatile target = (FARPROC)GetAddrInfoExW;
    target = (FARPROC)FlushProcessWriteBuffers;
    target = (FARPROC)BCryptVerifySignature;
#elif defined(ASYNC_IMPORTS)
    FARPROC volatile target = (FARPROC)GetAddrInfoExCancel;
    target = (FARPROC)GetAddrInfoExOverlappedResult;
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
