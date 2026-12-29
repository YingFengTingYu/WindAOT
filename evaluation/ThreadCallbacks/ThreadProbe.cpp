#include <chrono>
#include <condition_variable>
#include <mutex>
#include <thread>

#ifdef _WIN32
#define PROBE_API extern "C" __declspec(dllexport)
#define PROBE_CALL __cdecl
#else
#define PROBE_API extern "C" __attribute__((visibility("default")))
#define PROBE_CALL
#endif

using Probe = int (PROBE_CALL *)();

PROBE_API int PROBE_CALL thread_probe(Probe probe, int separate)
{
    if (!separate)
        return probe();

    int result = -1;
    std::thread worker([&]() { result = probe(); });
    worker.join();
    return result;
}

// Keep all synchronization in the helper. No managed timer or worker can
// satisfy the first wait while this native thread holds the callback.
using Notify = void (PROBE_CALL *)(void*, int);
static std::mutex monitor;
static std::condition_variable changed;
static bool ready;
static std::thread observer;

PROBE_API int PROBE_CALL begin_probe(Notify notify, void* cookie, int mode)
{
    if (mode == -1)
        return -1;
    if (mode == 0)
    {
        notify(cookie, mode);
        return 0;
    }
    ready = false;
    observer = std::thread([=]() {
        std::unique_lock<std::mutex> lock(monitor);
        changed.wait(lock, [] { return ready; });
        lock.unlock();
        std::this_thread::sleep_for(std::chrono::milliseconds(25));
        notify(cookie, mode);
    });
    return 1;
}

PROBE_API void PROBE_CALL signal_probe()
{
    std::lock_guard<std::mutex> lock(monitor);
    ready = true;
    changed.notify_one();
}

PROBE_API void PROBE_CALL finish_probe()
{
    if (observer.joinable()) observer.join();
}

PROBE_API void PROBE_CALL hold_probe()
{
    std::this_thread::sleep_for(std::chrono::milliseconds(25));
}
