#ifdef DN2CPP_WIN32_DLL_TLS
#include <windows.h>
#include "../../dn2cpp_thread_local.h"

// XP assigns static TLS only to images present at process startup. Use
// one dynamic index for this DLL. Allocate the per-thread state on demand
// because threads that predate LoadLibrary never receive THREAD_ATTACH.
namespace
{
DWORD index = TLS_OUT_OF_INDEXES;
}

dn2cpp_tls::State* dn2cpp_tls::State::lookup()
{
    // TlsGetValue resets last error even on success. A slot accessor
    // must be transparent to P/Invoke error capture.
    DWORD error = ::GetLastError();
    auto state = static_cast<State*>(::TlsGetValue(index));
    ::SetLastError(error);
    return state;
}

void dn2cpp_tls::State::bind(State* state)
{
    DWORD error = ::GetLastError();
    if (!::TlsSetValue(index, state)) std::abort();
    ::SetLastError(error);
}

extern "C" BOOL WINAPI DllMain(HINSTANCE, DWORD reason, LPVOID reserved)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        index = ::TlsAlloc();
        return index != TLS_OUT_OF_INDEXES;
    }
    // Skip process teardown. The CRT and other worker threads may already
    // have stopped. A failed load or explicit unload still releases the key.
    if (index != TLS_OUT_OF_INDEXES &&
        (reason == DLL_THREAD_DETACH || (reason == DLL_PROCESS_DETACH && !reserved)))
    {
        if (auto state = dn2cpp_tls::State::lookup()) dn2cpp_tls::State::dispose(state);
        if (reason == DLL_PROCESS_DETACH) ::TlsFree(index);
    }
    return TRUE;
}
#endif
