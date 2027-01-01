// Exercise queue accounting independently of when a real dispatch queue
// chooses to issue its terminal notification.
#include <atomic>
#include <cassert>
#include <cstdint>
#include <iostream>
#include <mutex>
#include <thread>
#include <vector>

template<class T> T& dn2cpp_never_destroyed() { return *new T; }
static std::atomic<int> pending{0};
void dn2cpp_native_task_join() { ++pending; }
void dn2cpp_native_task_leave() { --pending; }

#include "../../runtime/core/dn2cpp_apple_network.inc"

static dn2cpp_apple_network::Status deliver;
static int completions;
static void cancel(intptr_t) {}
static void callback(intptr_t state, int32_t code, intptr_t, intptr_t, void*)
{
    if (code == 103)
    {
        assert(state == 45 || state == 46);
        assert(pending.load() > 0);
        // Disposal can request cancellation again inside the notification.
        if (state == 45) dn2cpp_apple_nw_cancel(cancel, 11);
        ++completions;
    }
}

static int32_t initialize(void* status, void*, void*)
{
    deliver = reinterpret_cast<dn2cpp_apple_network::Status>(status);
    return 0;
}

static int32_t start(intptr_t connection, intptr_t)
{
    return connection == 17 ? -1 : 0;
}

static void immediate(intptr_t)
{
    deliver(46, 103, 0, 0, nullptr);
}

int main()
{
    dn2cpp_apple_nw_init(initialize, reinterpret_cast<void*>(&callback), nullptr, nullptr);
    dn2cpp_apple_nw_start(start, 17, 45);
    dn2cpp_apple_nw_cancel(cancel, 17);
    assert(pending == 0);
    dn2cpp_apple_nw_start(start, 11, 45);
    dn2cpp_apple_nw_start(start, 12, 46);
    assert(pending == 0); // idle connections do not defer deadlock detection
    dn2cpp_apple_nw_cancel(cancel, 11);
    dn2cpp_apple_nw_cancel(cancel, 11);
    assert(pending == 1);
    deliver(45, 4, 0, 0, nullptr); // a failure is not a cancellation
    assert(pending == 1);
    dn2cpp_apple_nw_cancel(immediate, 12);
    assert(pending == 1);
    std::thread worker([] { deliver(45, 103, 0, 0, nullptr); });
    worker.join();
    dn2cpp_apple_nw_cancel(cancel, 11);
    assert(pending == 0 && completions == 2);
    dn2cpp_apple_nw_start(start, 11, 46);
    dn2cpp_apple_nw_cancel(immediate, 11);
    assert(pending == 0 && completions == 3);
    dn2cpp_apple_nw_start(start, 11, 45);
    dn2cpp_apple_nw_cancel(cancel, 11);
    std::thread closing([] { deliver(45, 103, 0, 0, nullptr); });
    for (int i = 0; i < 100; ++i) dn2cpp_apple_nw_cancel(cancel, 11);
    closing.join();
    assert(pending == 0 && completions == 4);
    std::cout << "PASS native cancellation accounting\n";
}
