#pragma once

#include <cerrno>
#include <pthread.h>
#include <signal.h>

namespace dn2cpp_posix
{
#if defined(__ANDROID__) && defined(__arm__) && __ANDROID_API__ < 21
// Old ARM Bionic passes its four-byte sigset_t to rt_sigprocmask,
// which expects eight. The matching legacy libc call changes the calling
// thread's mask. Keep pthread_sigmask's direct-error and errno contract.
inline int pthread_sigmask(int how, const sigset_t* set, sigset_t* previous)
{
    const int saved = errno;
    const int result = ::sigprocmask(how, set, previous) == 0 ? 0 : errno;
    errno = saved;
    return result;
}
#else
using ::pthread_sigmask;
#endif
}
