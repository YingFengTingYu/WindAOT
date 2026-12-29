// Native half of CoreLib PosixSignalRegistration and System.Console on Unix.
// ABI and dispositions: dotnet/runtime, src/native/libs/System.Native/pal_signal.c.
// The managed IL owns the lists, registration order, scheduling and cancellation.
// .NET PAL reference copyright (c) .NET Foundation and Contributors.
// MIT license in src/WindAOT/notices/DOTNET-FOUNDATION-LICENSE.txt.
#include "dn2cpp_core.h"

#include <atomic>
#include <cerrno>
#include <chrono>
#include <climits>
#include <fcntl.h>
#include <mutex>
#include <pthread.h>
#include <signal.h>
#include <sys/wait.h>
#include <thread>
#include <unistd.h>

extern "C" int32_t SystemNative_GetPlatformSignalNumber(int32_t signal);
extern "C" void SystemNative_HandleNonCanceledPosixSignal(int32_t signal);
extern "C" void dn2cpp_console_initialize_terminal();
extern "C" void dn2cpp_console_reinitialize_terminal();
extern "C" void SystemNative_UninitializeTerminal();

void dn2cpp_set_signal_quiescer(int32_t (*stop)(std::chrono::steady_clock::time_point, bool));

namespace
{
using Handler = int32_t (*)(int32_t, int32_t);
using Invalidate = void (*)();
struct Disposition
{
    struct sigaction previous;
    bool installed;
    bool subscribed;
};

std::mutex& gate = dn2cpp_never_destroyed<std::mutex>();
Disposition dispositions[NSIG];
Handler handle;
Invalidate invalidate;
using ReapChildren = int32_t (*)(int32_t, int32_t);
ReapChildren reapChildren;
Invalidate configureAfterChild;
bool childConsolePending;

// A pre-existing native SIGCHLD action runs in its original signal context.
// The managed child and console callbacks run only on registered threads.
using NativeChild = void (*)(int);
using NativeChildInfo = void (*)(int, siginfo_t*, void*);
static_assert(Dn2CppWordLockFree<NativeChild>::value && Dn2CppWordLockFree<NativeChildInfo>::value,
              "Chaining SIGCHLD needs lock-free pointers");
Dn2CppAtomicWord<NativeChild> previousChild{nullptr};
Dn2CppAtomicWord<NativeChildInfo> previousChildInfo{nullptr};

// One wake byte per distinct pending signal, even when the worker is blocked
// in a managed callback. Count repeat deliveries without blocking a thread
// that may own a lock needed by the callback.
static_assert(Dn2CppWordLockFree<int>::value && Dn2CppWordLockFree<unsigned>::value,
              "Signal delivery needs lock-free int atomics");
static_assert(NSIG <= UCHAR_MAX + 1 && NSIG <= _POSIX_PIPE_BUF, "Signal pipe capacity");
Dn2CppAtomicWord<unsigned> pending[NSIG];
Dn2CppAtomicWord<int> owner{0}, writer{-1};
Dn2CppAtomicWord<unsigned> inHandler{0};
std::atomic<bool> exited{false};
pthread_t worker;
int reader = -1, output = -1;
bool configured;

bool wake(int fd, unsigned char code)
{
    ssize_t result;
    do
        result = ::write(fd, &code, 1);
    while (result < 0 && errno == EINTR);
    return result == 1;
}

void notify(int sig)
{
    int saved = errno;
    inHandler.fetch_add(1);
    int fd = writer.load();
    if (::getpid() != owner.load(std::memory_order_relaxed))
    {
        // A fork child has no worker. Never forward its signals to the parent.
        ::signal(sig, SIG_DFL);
        ::raise(sig);
    }
    else if (fd >= 0 && pending[sig].fetch_add(1, std::memory_order_relaxed) == 0)
    {
        if (!wake(fd, static_cast<unsigned char>(sig)))
            ::_exit(128 + sig); // Lost the pipe: never silently consume termination.
    }
    errno = saved;
    inHandler.fetch_sub(1);
}

void notify_child(int sig, siginfo_t* info, void* context)
{
    const int saved = errno;
    inHandler.fetch_add(1);
    if (::getpid() == owner.load(std::memory_order_relaxed))
    {
        if (auto detailed = previousChildInfo.load())
            detailed(sig, info, context);
        else if (auto simple = previousChild.load())
            simple(sig);
    }
    notify(sig);
    inHandler.fetch_sub(1);
    errno = saved;
}

bool ours(const struct sigaction& action)
{
    return (action.sa_flags & SA_SIGINFO) ? action.sa_sigaction == notify_child : action.sa_handler == notify;
}

bool install(int sig, bool passive = false)
{
    Disposition& d = dispositions[sig];
    struct sigaction current;
    if (::sigaction(sig, nullptr, &current) != 0)
        return false;
    if (d.installed && ours(current))
        return true;
    d.installed = false;
    d.previous = current;
    // Keep inherited SIG_IGN across exec, as the .NET PAL does.
    if (d.previous.sa_handler == SIG_IGN || (passive && d.previous.sa_handler != SIG_DFL))
        return true;
    if (sig == SIGCHLD && current.sa_handler != SIG_DFL)
    {
        const bool detailed = (current.sa_flags & SA_SIGINFO) != 0;
        previousChild.store(detailed ? nullptr : current.sa_handler);
        previousChildInfo.store(detailed ? current.sa_sigaction : nullptr);
        struct sigaction action = current;
        action.sa_flags = (action.sa_flags & ~SA_RESETHAND) | SA_RESTART | SA_NOCLDSTOP | SA_SIGINFO;
        action.sa_sigaction = notify_child;
        d.installed = ::sigaction(sig, &action, &d.previous) == 0;
        return d.installed;
    }
    // Only the three cancelable termination signals defer an existing handler
    // until dispatch. Never replace another owner's handler (including the
    // collector's suspension and restart hooks) for a raw signal.
    if (d.previous.sa_handler != SIG_DFL && sig != SIGINT && sig != SIGQUIT && sig != SIGTERM)
    {
        errno = EBUSY;
        return false;
    }

    struct sigaction action = {};
    ::sigemptyset(&action.sa_mask);
    action.sa_flags = SA_RESTART | (sig == SIGCHLD ? SA_NOCLDSTOP : 0);
    action.sa_handler = notify;
    d.installed = ::sigaction(sig, &action, &d.previous) == 0;
    return d.installed;
}

bool restore(int sig)
{
    Disposition& d = dispositions[sig];
    if (!d.installed)
        return true;
    // Never undo a host's subsequent change of disposition.
    struct sigaction current;
    if (::sigaction(sig, nullptr, &current) != 0)
        return false;
    if (ours(current) && ::sigaction(sig, &d.previous, nullptr) != 0)
        return false;
    d.installed = false;
    return true;
}

bool invalidates(int sig)
{
    return sig == SIGWINCH || sig == SIGCONT || sig == SIGCHLD;
}

int32_t managed_signal(int sig)
{
    // Unnamed platform signals use the managed ThreadPool path (Invalid = 0).
    for (int value = -1; value >= -11; --value)
        if (SystemNative_GetPlatformSignalNumber(value) == sig)
            return value;
    return 0;
}

void dispatch(int sig)
{
    Handler callback;
    Invalidate refresh;
    ReapChildren reap = nullptr;
    bool all = false;
    {
        std::lock_guard<std::mutex> guard(gate);
        callback = dispositions[sig].subscribed ? handle : nullptr;
        refresh = invalidates(sig) ? invalidate : nullptr;
        if (sig == SIGCHLD)
        {
            reap = reapChildren;
            all = ::getpid() == 1 || dispositions[sig].previous.sa_handler == SIG_IGN;
            if (all && !reap)
            {
                // PID 1 inherits orphans. Until managed child tracking starts,
                // reap them here under the same gate as registration.
                int status;
                pid_t child;
                do { child = ::waitpid(-1, &status, WNOHANG); }
                while (child > 0 || (child < 0 && errno == EINTR));
            }
        }
    }
    // Managed code may unregister while holding its own monitor. Never enter
    // it with gate held. These UCO callbacks run on a foreign pthread.
    if (refresh || callback || reap)
        dn2cpp_gc_ensure_thread_registered();
    if (refresh)
        refresh();
    if (reap && reap(all ? 1 : 0, callback ? 0 : 1))
    {
        std::lock_guard<std::mutex> guard(gate);
        childConsolePending = true;
    }
    if (!callback || callback(sig, managed_signal(sig)) == 0)
        SystemNative_HandleNonCanceledPosixSignal(sig);
}

void* process_signals(void*)
{
    for (;;)
    {
        unsigned char sig;
        ssize_t n = ::read(reader, &sig, 1);
        if (n < 0 && errno == EINTR)
            continue;
        if (n != 1 || sig == 0 || sig >= NSIG)
            break;
        unsigned count = pending[sig].exchange(0, std::memory_order_relaxed);
        while (count-- && writer.load() >= 0)
            dispatch(sig);
    }
    exited.store(true);
    return nullptr;
}

// A shared library must not leave a thread or signal handler in unmapped
// code. Quiesces are serialized by dn2cpp_runtime_quiesce. On timeout retain
// the descriptors and join handle so a later attempt can finish safely.
int32_t quiesce(std::chrono::steady_clock::time_point deadline, bool infinite)
{
    {
        std::lock_guard<std::mutex> guard(gate);
        if (reader < 0)
            return 0;
        if (::pthread_equal(worker, ::pthread_self()))
            return -1;
        if (writer.load() >= 0)
        {
            for (int sig = 1; sig < NSIG; ++sig)
                if (!restore(sig))
                    return -1;
            configured = false;
            writer.store(-1);
            if (!wake(output, 0))
                return -1;
        }
    }
    while (!exited.load() || inHandler.load())
    {
        if (!infinite && std::chrono::steady_clock::now() >= deadline)
            return -1;
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    if (::pthread_join(worker, nullptr) != 0)
        return -1;
    std::lock_guard<std::mutex> guard(gate);
    ::close(reader);
    ::close(output);
    reader = output = -1;
    childConsolePending = false;
    return 1;
}

bool start_worker()
{
    int fds[2];
#if defined(__linux__)
    if (::pipe2(fds, O_CLOEXEC) != 0)
        return false;
#else
    if (::pipe(fds) != 0)
        return false;
#endif
    int error = 0;
#if !defined(__linux__)
    if (::fcntl(fds[0], F_SETFD, FD_CLOEXEC) < 0 || ::fcntl(fds[1], F_SETFD, FD_CLOEXEC) < 0)
        error = errno;
#endif
    if (::fcntl(fds[1], F_SETFL, O_NONBLOCK) < 0)
        error = errno;
    if (!error)
    {
        for (auto& count : pending)
            count.store(0);
        exited.store(false);
        reader = fds[0];
        error = ::pthread_create(&worker, nullptr, process_signals, nullptr);
        if (!error)
        {
            output = fds[1];
            owner.store(::getpid());
            writer.store(output);
            return true;
        }
    }
    reader = -1;
    ::close(fds[0]);
    ::close(fds[1]);
    errno = error;
    return false;
}

bool ensure_worker()
{
    if (configured)
        return true;
    if (reader >= 0 && writer.load() < 0)
    {
        errno = EBUSY; // An outstanding quiesce owns this worker.
        return false;
    }
    dn2cpp_set_signal_quiescer(quiesce);
    if (reader < 0 && !start_worker())
        return false;
    for (int sig = 1; sig < NSIG; ++sig)
        if (dispositions[sig].subscribed && !install(sig))
            return false;
    if (reapChildren && !install(SIGCHLD))
        return false;
    if (invalidate)
    {
        install(SIGCHLD, true);
        install(SIGWINCH, true);
    }
    configured = install(SIGINT, true) && install(SIGQUIT, true) && install(SIGCONT, true);
    return configured;
}
}

extern "C" int32_t SystemNative_InitializeTerminalAndSignalHandling()
{
    std::lock_guard<std::mutex> guard(gate);
    dn2cpp_console_initialize_terminal();
    return ensure_worker();
}

extern "C" void SystemNative_SetTerminalInvalidationHandler(Invalidate callback)
{
    std::lock_guard<std::mutex> guard(gate);
    invalidate = callback;
    if (configured)
    {
        install(SIGCHLD, true);
        install(SIGWINCH, true);
    }
}

extern "C" void dn2cpp_register_child_callbacks(ReapChildren reap, Invalidate configure)
{
    {
        std::lock_guard<std::mutex> guard(gate);
        if (configure)
            configureAfterChild = configure;
        if (!reap)
            return;
        if (ensure_worker() && install(SIGCHLD))
        {
            reapChildren = reap;
            return;
        }
    }
    dn2cpp_throw_platform_not_supported("Cannot start the SIGCHLD worker");
}

extern "C" void SystemNative_SetPosixSignalHandler(Handler callback)
{
    std::lock_guard<std::mutex> guard(gate);
    handle = callback;
}

extern "C" int32_t SystemNative_EnablePosixSignalHandling(int32_t sig)
{
    std::lock_guard<std::mutex> guard(gate);
    if (!handle || sig <= 0 || sig >= NSIG)
    {
        errno = EINVAL;
        return 0;
    }
    if (!ensure_worker() || !install(sig))
        return 0;
    dispositions[sig].subscribed = true;
    return 1;
}

extern "C" void SystemNative_DisablePosixSignalHandling(int32_t sig)
{
    if (sig <= 0 || sig >= NSIG)
        return;
    std::lock_guard<std::mutex> guard(gate);
    Disposition& d = dispositions[sig];
    d.subscribed = false;
    if (sig == SIGCHLD && reapChildren)
        return;
    bool needed = sig == SIGINT || sig == SIGQUIT || sig == SIGCONT || (invalidate && invalidates(sig));
    if (!needed || d.previous.sa_handler != SIG_DFL)
        restore(sig);
}

extern "C" void SystemNative_HandleNonCanceledPosixSignal(int32_t sig)
{
    if (sig <= 0 || sig >= NSIG)
        return;
    switch (sig)
    {
        case SIGCONT:
            dn2cpp_console_reinitialize_terminal();
            return;
        case SIGTSTP: case SIGTTIN: case SIGTTOU:
        case SIGCHLD:
        {
            Invalidate deferred = nullptr;
            {
                std::lock_guard<std::mutex> guard(gate);
                if (childConsolePending)
                {
                    childConsolePending = false;
                    deferred = configureAfterChild;
                }
            }
            if (deferred)
            {
                dn2cpp_gc_ensure_thread_registered();
                deferred();
            }
            return;
        }
        case SIGWINCH: case SIGURG:
            return;
    }
    {
        std::lock_guard<std::mutex> guard(gate);
        if (dispositions[sig].previous.sa_handler == SIG_IGN)
            return;
        restore(sig);
    }
    SystemNative_UninitializeTerminal();
    ::kill(::getpid(), sig);
}
