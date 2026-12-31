#pragma once

#include <condition_variable>
#include <cstdint>
#include <mutex>

#ifdef GC_WIND_COOPERATIVE
#include <chrono>

// The blocking callback must touch native wait state only. Its caller's
// registers and stack remain roots until the collector lets it return.
void dn2cpp_gc_blocking_call(void (*fn)(void*), void* state);

template<class F>
inline void dn2cpp_gc_wait(F action)
{
    dn2cpp_gc_blocking_call([](void* data) { (*static_cast<F*>(data))(); }, &action);
}

class Dn2CppCondition : public std::condition_variable
{
    using Lock = std::unique_lock<std::mutex>;
    using Base = std::condition_variable;
    using Status = decltype(std::cv_status::timeout); // VC11 emulates scoped enums.
public:
    void wait(Lock& lock)
    {
        dn2cpp_gc_wait([&] { Base::wait(lock); });
    }

    template<class Predicate>
    void wait(Lock& lock, Predicate ready)
    {
        while (!ready()) wait(lock);
    }

    template<class Clock, class Duration>
    Status wait_until(Lock& lock, const std::chrono::time_point<Clock, Duration>& deadline)
    {
        Status result;
        dn2cpp_gc_wait([&] { result = Base::wait_until(lock, deadline); });
        return result;
    }

    template<class Clock, class Duration, class Predicate>
    bool wait_until(Lock& lock, const std::chrono::time_point<Clock, Duration>& deadline, Predicate ready)
    {
        while (!ready())
            if (wait_until(lock, deadline) == std::cv_status::timeout) return ready();
        return true;
    }

    template<class Rep, class Period>
    Status wait_for(Lock& lock, const std::chrono::duration<Rep, Period>& duration)
    {
        return wait_until(lock, std::chrono::steady_clock::now() + duration);
    }

    template<class Rep, class Period, class Predicate>
    bool wait_for(Lock& lock, const std::chrono::duration<Rep, Period>& duration, Predicate ready)
    {
        return wait_until(lock, std::chrono::steady_clock::now() + duration, ready);
    }
};
#else
using Dn2CppCondition = std::condition_variable;

template<class F>
inline void dn2cpp_gc_wait(F action)
{
    action();
}
#endif

bool dn2cpp_on_entry_thread();
void dn2cpp_entry_wait(const void* condition, std::unique_lock<std::mutex>& lock);
void dn2cpp_entry_resume();
void dn2cpp_entry_notify(const void* condition, bool runnable);

// A poll of several objects cannot hold a single predicate lock. Sample before
// probing them so a signal racing the decision to park wins the handoff.
struct Dn2CppEntryPollingWait
{
    explicit Dn2CppEntryPollingWait(bool indefinite);
    ~Dn2CppEntryPollingWait();
    uint64_t sample() const;
    void park_if_unchanged(uint64_t sample) const;
    void resume() const;
    const bool observing;
};

bool dn2cpp_scheduler_has_work();
void dn2cpp_entry_poll_changed();

// An indefinite managed wait parks the entry thread. The signaler restores it
// as a possible task settler before it can block on work the entry will do.
class Dn2CppWaitCondition : public Dn2CppCondition
{
public:
    void wait(std::unique_lock<std::mutex>& lock)
    {
        if (!dn2cpp_on_entry_thread())
            return Dn2CppCondition::wait(lock);
        dn2cpp_entry_wait(this, lock);
        dn2cpp_entry_resume();
    }

    template<class Predicate>
    void wait(std::unique_lock<std::mutex>& lock, Predicate ready)
    {
        if (!dn2cpp_on_entry_thread())
            return Dn2CppCondition::wait(lock, ready);
        if (!ready())
        {
            do {
                dn2cpp_entry_wait(this, lock);
            } while (!ready());
            dn2cpp_entry_resume();
        }
    }

    void notify_one()
    {
        dn2cpp_entry_notify(this, true);
        std::condition_variable::notify_one();
    }

    void notify_all()
    {
        dn2cpp_entry_notify(this, true);
        std::condition_variable::notify_all();
    }

    void recheck()
    {
        dn2cpp_entry_notify(this, false);
        std::condition_variable::notify_all();
    }
};
