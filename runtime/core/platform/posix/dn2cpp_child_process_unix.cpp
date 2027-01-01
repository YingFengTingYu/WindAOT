// Linux process and pipe ABI used by .NET 11 System.Diagnostics.Process
// and System.IO.Pipes. Contracts: dotnet/runtime src/native/libs/System.Native/
// pal_process.h, pal_io.h and pal_signal.h. The managed ProcessWaitState
// owns the child table, exit notifications and terminal reference counts.
// .NET PAL reference copyright (c) .NET Foundation and Contributors.
// MIT license in src/WindAOT/notices/DOTNET-FOUNDATION-LICENSE.txt.
#if defined(__linux__)

#include <algorithm>
#include <cerrno>
#include <climits>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <grp.h>
#include "dn2cpp_posix_signals.h"
#include <signal.h>
#include <sys/prctl.h>
#include <sys/syscall.h>
#include <sys/wait.h>
#include <unistd.h>

using ReapChildren = int32_t (*)(int32_t, int32_t);
using ConfigureConsole = void (*)();
extern "C" void dn2cpp_register_child_callbacks(ReapChildren, ConfigureConsole);
extern "C" int32_t SystemNative_GetPlatformSignalNumber(int32_t);

namespace
{
static_assert(sizeof(int) == sizeof(int32_t) && sizeof(gid_t) == sizeof(uint32_t), "Linux process ABI");

int error_result(int code)
{
    errno = code;
    return -1;
}

int descriptor(int fd, int command, int value = 0)
{
    int result;
    do { result = ::fcntl(fd, command, value); } while (result < 0 && errno == EINTR);
    return result;
}

int make_pipe(int pair[2], int mask)
{
    int result;
    do { result = ::pipe2(pair, mask); } while (result < 0 && errno == EINTR);
    return result;
}

int change_nonblocking(int fd, bool enable)
{
    int flags = descriptor(fd, F_GETFL);
    if (flags < 0)
        return -1;
    return descriptor(fd, F_SETFL, enable ? flags | O_NONBLOCK : flags & ~O_NONBLOCK);
}

int close_pair(int pair[2], int error)
{
    // A Linux close releases the descriptor even if it reports EINTR. Retrying
    // could close a descriptor opened by another thread in the meantime.
    ::close(pair[0]);
    ::close(pair[1]);
    return error_result(error);
}

struct Launch
{
    const char* path;
    char* const* arguments;
    char* const* environment;
    const char* directory;
    bool setCredentials;
    uid_t uid;
    gid_t gid;
    const gid_t* groups;
    int groupCount;
    int standard[3];
    const int32_t* inherited;
    int inheritCount;
    bool detached;
    bool parentDeath;
    sigset_t mask;
    int32_t pid;
    int error;
};

// Use a CLOEXEC error channel for the entire startup protocol. EOF means
// execve closed it. A reported failure must be reaped before returning errno.
[[noreturn]] void child_failure(int channel)
{
    const int code = errno;
    ssize_t written;
    do { written = ::write(channel, &code, sizeof(code)); } while (written < 0 && errno == EINTR);
    ::_exit(127);
}

int restrict_descriptors()
{
#if defined(SYS_close_range) && !defined(__ANDROID__)
    // Linux 5.11 and later. Mark instead of closing so that exec errors can
    // still reach the parent. No dependency on a new glibc wrapper.
    constexpr unsigned closeOnExec = 1U << 2;
    if (::syscall(SYS_close_range, 3U, UINT_MAX, closeOnExec) == 0)
        return 0;
    if (errno != ENOSYS && errno != EINVAL && errno != EPERM)
        return -1;
#endif
#if defined(SYS_getdents64)
    // Older kernels: enumerate the fork child's private table. opendir and
    // readdir can allocate, so consume the Linux getdents64 records directly.
    int dir;
    do { dir = ::open("/proc/self/fd", O_RDONLY | O_DIRECTORY | O_CLOEXEC); } while (dir < 0 && errno == EINTR);
    if (dir < 0)
        return -1;
    char block[1024];
    for (;;)
    {
        long bytes;
        do { bytes = ::syscall(SYS_getdents64, dir, block, sizeof(block)); } while (bytes < 0 && errno == EINTR);
        if (bytes <= 0)
        {
            const int error = errno;
            ::close(dir);
            if (bytes < 0)
                errno = error;
            return bytes == 0 ? 0 : -1;
        }
        for (long offset = 0; offset < bytes; )
        {
            // d_ino and d_off are both 64-bit, including on 32-bit targets.
            constexpr int nameOffset = 19;
            uint16_t length;
            if (bytes - offset <= nameOffset)
                return error_result(EIO);
            std::memcpy(&length, block + offset + 16, sizeof(length));
            if (length <= nameOffset || length > bytes - offset)
                return error_result(EIO);
            int fd = 0;
            for (int j = nameOffset; j < length; ++j)
            {
                const char c = block[offset + j];
                if (c < '0' || c > '9')
                    break;
                fd = fd * 10 + (c - '0');
            }
            if (fd > 2 && fd != dir && descriptor(fd, F_SETFD, FD_CLOEXEC) < 0)
                return -1;
            offset += length;
        }
    }
#else
    errno = ENOTSUP;
    return -1;
#endif
}

// The group buffers are allocated before fork. A non-privileged request for
// the caller's own identity can keep the current groups if every one of
// them is already permitted by the requested list.
bool set_groups(const Launch& request, gid_t* current, const gid_t* allowed)
{
    int count = request.groupCount;
#if defined(NGROUPS_MAX)
    if (count > NGROUPS_MAX)
        count = NGROUPS_MAX;
#endif
#if defined(SYS_setgroups32)
    const long result = ::syscall(SYS_setgroups32, count, request.groups);
#else
    const long result = ::syscall(SYS_setgroups, count, request.groups);
#endif
    if (result == 0)
        return true;
    if (errno != EPERM)
        return false;
    int n = ::getgroups(request.groupCount, current);
    if (n < 0 || n > request.groupCount)
    {
        errno = EPERM;
        return false;
    }
    for (int i = 0; i < n; ++i)
    {
        int lo = 0, hi = request.groupCount;
        while (lo < hi)
        {
            const int mid = lo + (hi - lo) / 2;
            if (allowed[mid] < current[i])
                lo = mid + 1;
            else
                hi = mid;
        }
        if (lo == request.groupCount || allowed[lo] != current[i])
        {
            errno = EPERM;
            return false;
        }
    }
    return true;
}

// No allocation, stdio, managed callbacks or locks in the fork child. The
// parent's other threads may be holding any of the process's library locks.
[[noreturn]] void exec_child(const Launch& request, int channel, pid_t parent, gid_t* current, const gid_t* allowed)
{
    struct sigaction action{};
    action.sa_handler = SIG_DFL;
    ::sigemptyset(&action.sa_mask);
    for (int number = 1; number < NSIG; ++number)
    {
        if (number == SIGSTOP || number == SIGKILL)
            continue;
        struct sigaction old;
        if (::sigaction(number, nullptr, &old) == 0 && old.sa_handler != SIG_DFL && old.sa_handler != SIG_IGN
            && ::sigaction(number, &action, nullptr) != 0)
            child_failure(channel);
    }

    // Follow PAL order. In particular, stderr=1 selects the child's
    // already-redirected stdout, not the parent's original descriptor.
    for (int i = 0; i < 3; ++i)
    {
        const int source = request.standard[i];
        if (source == -1 || source == i)
            continue;
        int result;
        do { result = ::dup2(source, i); } while (result < 0 && errno == EINTR);
        if (result < 0)
            child_failure(channel);
    }

    if (request.detached && ::setsid() < 0)
        child_failure(channel);
    if (request.setCredentials && (!set_groups(request, current, allowed) ||
            ::setgid(request.gid) < 0 || ::setuid(request.uid) < 0))
        child_failure(channel);
    if (request.directory)
    {
        int result;
        do { result = ::chdir(request.directory); } while (result < 0 && errno == EINTR);
        if (result < 0)
            child_failure(channel);
    }
    if (request.inheritCount >= 0)
    {
        if (restrict_descriptors() < 0)
            child_failure(channel);
        for (int i = 0; i < request.inheritCount; ++i)
        {
            const int fd = request.inherited[i];
            if (fd < 3 || fd == channel)
                continue;
            if (descriptor(fd, F_SETFD, 0) < 0 && errno != EBADF)
                child_failure(channel);
        }
    }
    if (request.parentDeath)
    {
        if (::prctl(PR_SET_PDEATHSIG, static_cast<unsigned long>(SIGKILL), 0UL, 0UL, 0UL) < 0)
            child_failure(channel);
        if (::getppid() != parent)
        {
            errno = ESRCH;
            child_failure(channel);
        }
    }
    if (::sigprocmask(SIG_SETMASK, &request.mask, nullptr) != 0)
        child_failure(channel);
    ::execve(request.path, request.arguments, request.environment);
    child_failure(channel);
}

pthread_mutex_t launchGate = PTHREAD_MUTEX_INITIALIZER;

// Serialize just the error pipe's lifetime up to the parent closing its
// writer. No concurrent launch then inherits another launch's write end.
pid_t fork_child(const Launch& request, int& reader, gid_t* current, const gid_t* allowed)
{
    // A bad source must not become valid by aliasing our private error pipe.
    // Descriptors 0-2 may be provided by earlier redirections inside the child.
    for (int fd : request.standard)
        if (fd > STDERR_FILENO && descriptor(fd, F_GETFD) < 0)
            return -1;
    int channel[2];
    if (make_pipe(channel, O_CLOEXEC) != 0)
        return -1;
    if (channel[1] <= STDERR_FILENO)
    {
        int high = descriptor(channel[1], F_DUPFD_CLOEXEC, 3);
        if (high < 0)
            return close_pair(channel, errno);
        ::close(channel[1]);
        channel[1] = high;
    }
    const pid_t parent = ::getpid();
    const pid_t child = ::fork();
    if (child == 0)
    {
        ::close(channel[0]);
        exec_child(request, channel[1], parent, current, allowed);
    }
    if (child < 0)
        return close_pair(channel, errno);
    ::close(channel[1]);
    reader = channel[0];
    return child;
}

int launch(const Launch& request)
{
    gid_t* current = nullptr;
    gid_t* allowed = nullptr;
    if (request.setCredentials && request.groupCount)
    {
        const size_t n = static_cast<size_t>(request.groupCount);
        if (n > SIZE_MAX / (2 * sizeof(gid_t)))
            return error_result(ENOMEM);
        current = static_cast<gid_t*>(std::malloc(n * 2 * sizeof(gid_t)));
        if (!current)
            return error_result(ENOMEM);
        allowed = current + n;
        std::memcpy(allowed, request.groups, n * sizeof(gid_t));
        std::sort(allowed, allowed + n);
    }

    sigset_t all, saved;
    ::sigfillset(&all);
    int error = dn2cpp_posix::pthread_sigmask(SIG_SETMASK, &all, &saved);
    pid_t pid = -1;
    int reader = -1;
    if (!error)
    {
        error = ::pthread_mutex_lock(&launchGate);
        if (!error)
        {
            pid = fork_child(request, reader, current, allowed);
            if (pid < 0)
                error = errno;
            ::pthread_mutex_unlock(&launchGate);
        }
        dn2cpp_posix::pthread_sigmask(SIG_SETMASK, &saved, nullptr);
    }
    std::free(current);
    if (pid < 0)
        return error_result(error);

    // The child writes one int, well below PIPE_BUF. Read exactly that
    // or EOF, and never report a failed exec as a process with exit code 127.
    ssize_t bytes;
    do { bytes = ::read(reader, &error, sizeof(error)); } while (bytes < 0 && errno == EINTR);
    if (bytes < 0)
        error = errno;
    else if (bytes > 0 && bytes != sizeof(error))
        error = EIO;
    ::close(reader);
    if (bytes == 0)
        return pid;
    int status;
    while (::waitpid(pid, &status, 0) < 0 && errno == EINTR) {}
    return error_result(error);
}

// PR_SET_PDEATHSIG follows the thread that forked, not the thread group.
// Only requests for that option run on this process-lifetime thread. The
// calling thread retains its pinned request and supplies the child mask.
class ParentThread
{
    pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
    pthread_cond_t changed = PTHREAD_COND_INITIALIZER;
    pthread_t worker{};
    Launch* pending = nullptr;
    bool running = false;
    bool stopping = false;

    static void* run(void* context)
    {
        ParentThread* self = static_cast<ParentThread*>(context);
        ::pthread_mutex_lock(&self->lock);
        for (;;)
        {
            while (!self->pending && !self->stopping)
                ::pthread_cond_wait(&self->changed, &self->lock);
            if (!self->pending)
                break;
            Launch& request = *self->pending;
            request.pid = launch(request);
            request.error = errno;
            self->pending = nullptr;
            ::pthread_cond_broadcast(&self->changed);
        }
        ::pthread_mutex_unlock(&self->lock);
        return nullptr;
    }
public:
    int submit(Launch& request)
    {
        ::pthread_mutex_lock(&lock);
        if (!running)
        {
            const int error = ::pthread_create(&worker, nullptr, run, this);
            if (error)
            {
                ::pthread_mutex_unlock(&lock);
                return error_result(error);
            }
            running = true;
        }
        while (pending && !stopping)
            ::pthread_cond_wait(&changed, &lock);
        if (stopping)
        {
            ::pthread_mutex_unlock(&lock);
            return error_result(EBUSY);
        }
        pending = &request;
        ::pthread_cond_broadcast(&changed);
        while (pending == &request)
            ::pthread_cond_wait(&changed, &lock);
        ::pthread_mutex_unlock(&lock);
        return request.pid < 0 ? error_result(request.error) : request.pid;
    }

    ~ParentThread()
    {
        // Shared library unload and sanitizer builds may run destructors.
        if (running)
        {
            ::pthread_mutex_lock(&lock);
            stopping = true;
            ::pthread_cond_broadcast(&changed);
            ::pthread_mutex_unlock(&lock);
            ::pthread_join(worker, nullptr);
        }
    }
};
} // namespace

extern "C" {

int32_t SystemNative_IsAtomicNonInheritablePipeCreationSupported()
{
    return 1; // Linux pipe2(O_CLOEXEC)
}

// ConsolePal in .NET 10 owns a duplicate of each standard descriptor.
intptr_t SystemNative_Dup(intptr_t fd)
{
    return descriptor(static_cast<int>(fd), F_DUPFD_CLOEXEC);
}

int32_t SystemNative_FcntlSetIsNonBlocking(intptr_t fd, int32_t enable)
{
    return change_nonblocking(static_cast<int>(fd), enable != 0);
}

int32_t SystemNative_FcntlSetFD(intptr_t fd, int32_t flags)
{
    // Linux F_SETFD consumes FD_CLOEXEC (bit 0). The .NET PAL translates
    // through OpenFlags first, yielding -1 for an unrecognized combination.
    const bool valid = (flags & ~0x13ff) == 0 && (flags & 15) <= 2;
    return descriptor(static_cast<int>(fd), F_SETFD, valid && !(flags & 1) ? 0 : FD_CLOEXEC);
}

int32_t SystemNative_Pipe(int32_t* fds, int32_t flags)
{
    constexpr int closeOnExec = 0x10, nonblockingRead = 0x400, nonblockingWrite = 0x800;
    if (flags & ~(closeOnExec | nonblockingRead | nonblockingWrite))
        return error_result(EINVAL);
    if (!fds)
        return error_result(EFAULT);
    // Always let the kernel write to native storage, including when the
    // caller supplies a managed array on a GC-protected page.
    int pair[2];
    if (make_pipe(pair, (flags & closeOnExec) ? O_CLOEXEC : 0) < 0)
        return -1;
    if (((flags & nonblockingRead) && change_nonblocking(pair[0], true) < 0)
        || ((flags & nonblockingWrite) && change_nonblocking(pair[1], true) < 0))
        return close_pair(pair, errno);
    fds[0] = pair[0];
    fds[1] = pair[1];
    return 0;
}

int32_t SystemNative_ForkAndExecProcess(const char* path, char* const* arguments, char* const* environment,
    const char* directory, int32_t setCredentials, uint32_t uid, uint32_t gid, const uint32_t* groups,
    int32_t groupCount, int32_t* childPid, int32_t input, int32_t output, int32_t errorOutput,
    const int32_t* inherited, int32_t inheritCount, int32_t detached, int32_t parentDeath, int32_t suspended)
{
    if (!childPid)
        return error_result(EFAULT);
    *childPid = -1;
    if (!path || !arguments || !environment || (groupCount > 0 && !groups) || (inheritCount > 0 && !inherited))
        return error_result(EFAULT);
    if (groupCount < 0 || inheritCount < -1)
        return error_result(EINVAL);
    if (suspended)
        return error_result(ENOTSUP);

    Launch request = { path, arguments, environment, directory, setCredentials != 0, uid, gid,
        groups, groupCount, { input, output, errorOutput }, inherited, inheritCount, detached != 0,
        parentDeath != 0, {}, -1, 0 };
    int error = dn2cpp_posix::pthread_sigmask(SIG_SETMASK, nullptr, &request.mask);
    if (error)
        return error_result(error);
#if !defined(__ANDROID__) && !defined(__BIONIC__)
    // Bionic has no pthread cancellation or cancellation state to suppress.
    int previous;
    error = ::pthread_setcancelstate(PTHREAD_CANCEL_DISABLE, &previous);
    if (error)
        return error_result(error);
#endif
    if (request.parentDeath)
    {
        static ParentThread parent;
        *childPid = parent.submit(request);
    }
    else
        *childPid = launch(request);
#if !defined(__ANDROID__) && !defined(__BIONIC__)
    error = errno;
    ::pthread_setcancelstate(previous, nullptr);
    errno = error;
#endif
    return *childPid < 0 ? -1 : 0;
}

int32_t SystemNative_WaitIdAnyExitedNoHangNoWait()
{
    siginfo_t info{};
    int result;
    do { result = ::waitid(P_ALL, 0, &info, WEXITED | WNOHANG | WNOWAIT); } while (result < 0 && errno == EINTR);
    return result == 0 ? info.si_pid : (errno == ECHILD ? 0 : -1);
}

int32_t SystemNative_WaitPidExitedNoHang(int32_t pid, int32_t* exitCode, int32_t* terminatingSignal)
{
    if (!exitCode || !terminatingSignal)
        return error_result(EFAULT);
    *exitCode = 0;
    *terminatingSignal = 0;
    int status;
    pid_t child;
    do { child = ::waitpid(pid, &status, WNOHANG); } while (child < 0 && errno == EINTR);
    if (child > 0)
    {
        if (WIFEXITED(status))
            *exitCode = WEXITSTATUS(status);
        else if (WIFSIGNALED(status))
        {
            const int number = WTERMSIG(status);
            *exitCode = 128 + number;
            *terminatingSignal = number; // Unnamed Unix signals keep their native number.
            for (int managed = -1; managed >= -11; --managed)
                if (SystemNative_GetPlatformSignalNumber(managed) == number)
                {
                    *terminatingSignal = managed;
                    break;
                }
        }
    }
    return child;
}

void SystemNative_RegisterForSigChld(ReapChildren callback)
{
    dn2cpp_register_child_callbacks(callback, nullptr);
}

void SystemNative_SetDelayedSigChildConsoleConfigurationHandler(ConfigureConsole callback)
{
    dn2cpp_register_child_callbacks(nullptr, callback);
}
} // extern "C"

#endif // __linux__
