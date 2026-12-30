// The signal handler can interrupt the same scalar operations on its owner
// thread. A mutex-based libatomic emulation cannot meet this contract.
#include "../../runtime/core/dn2cpp_atomic_word.h"
#include <csignal>
#include <cstdio>
#include <pthread.h>
#include <sched.h>

namespace
{
constexpr unsigned count = 512;
Dn2CppAtomicWord<unsigned> received(0), balance(0), flags(1);
unsigned mainValue = 0, signalValue = 0;
Dn2CppAtomicWord<unsigned*> slot(&mainValue);
pthread_t owner;
void handler(int)
{
    balance.fetch_add(1);
    flags.fetch_or(2u);
    slot.exchange(&signalValue);
    received.fetch_add(1);
}

void* send(void*)
{
    for (unsigned i = 0; i < count; ++i)
    {
        if (pthread_kill(owner, SIGUSR1) != 0)
            return &signalValue;
        // Don't allow POSIX signal coalescing to change the expected count.
        while (received.load() != i + 1)
            sched_yield();
    }
    return nullptr;
}
}

int main()
{
    static_assert(Dn2CppWordLockFree<unsigned>::value &&
                  Dn2CppWordLockFree<unsigned*>::value, "Requires signal-safe lock-free words");
    struct sigaction action{};
    action.sa_handler = handler;
    sigemptyset(&action.sa_mask);
    if (sigaction(SIGUSR1, &action, nullptr) != 0)
        return 1;
    owner = pthread_self();
    pthread_t sender;
    if (pthread_create(&sender, nullptr, send, nullptr) != 0)
        return 2;
    while (received.load() != count)
    {
        balance.fetch_add(4);
        balance.fetch_sub(4);
        flags.fetch_or(1u);
        slot.exchange(&mainValue);
    }
    void* error = nullptr;
    if (pthread_join(sender, &error) != 0 || error != nullptr ||
        balance.load() != count || flags.load() != 3u ||
        (slot.load() != &mainValue && slot.load() != &signalValue))
        return 3;
    std::printf("PASS signal=%u balance=%u flags=%u\n", received.load(), balance.load(), flags.load());
    return 0;
}
