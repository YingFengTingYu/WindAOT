#pragma once

// Use native C++11 TLS whenever the target supports it. Older Darwin targets
// lack TLV image support. XP doesn't allocate static TLS in LoadLibrary DLLs.
// Give each declaration its own addressable object even when types coincide.
#if defined(DN2CPP_PTHREAD_TLS) || defined(DN2CPP_WIN32_DLL_TLS)
#define DN2CPP_KEYED_TLS
#include <cstdlib>
#include <new>
#ifdef DN2CPP_PTHREAD_TLS
#include <pthread.h>
#endif
#include <type_traits>

namespace dn2cpp_tls
{
struct Slot
{
    const void* identity;
    Slot* next;
    void (*destroy)(Slot*);
};

template<class T>
struct Value : Slot
{
    T data{};
};

// A single key per image. Per-slot keys exhaust platform limits in large
// assemblies and their destructors have no guaranteed order. A foreign GC
// registration guard must still see the original scalar slots when it releases
// pinned roots, even if those slots were populated after registration.
struct State
{
    Slot* owners = nullptr;
    Slot* plain = nullptr;

#ifdef DN2CPP_WIN32_DLL_TLS
    static State* lookup();
    static void bind(State* state);
#else
    static pthread_key_t key()
    {
        static const pthread_key_t index = [] {
            pthread_key_t k;
            if (pthread_key_create(&k, dispose) != 0) std::abort();
            return k;
        }();
        return index;
    }

    static void bind(State* state)
    {
        if (pthread_setspecific(key(), state) != 0) std::abort();
    }

    static State* lookup() { return static_cast<State*>(pthread_getspecific(key())); }
#endif

    static void drain(Slot*& head)
    {
        while (head)
        {
            Slot* entry = head;
            head = entry->next;
            entry->destroy(entry);
        }
    }

    static void dispose(void* user)
    {
        // POSIX clears the key before calling us. Reinstall it so destructors
        // can access thread storage, then clear it to prevent another pass.
        State* self = static_cast<State*>(user);
        bind(self);
        drain(self->owners);
        drain(self->plain);
        bind(nullptr);
        delete self;
    }

    static State& current()
    {
        State* state = lookup();
        if (!state)
        {
            state = new (std::nothrow) State;
            if (!state) std::abort();
            bind(state);
        }
        return *state;
    }

    template<class T>
    T& get(const void* identity)
    {
        Slot*& head = std::is_trivially_destructible<T>::value ? plain : owners;
        for (Slot* slot = head; slot; slot = slot->next)
            if (slot->identity == identity) return static_cast<Value<T>*>(slot)->data;
        Value<T>* slot = new (std::nothrow) Value<T>;
        if (!slot) std::abort();
        slot->identity = identity;
        slot->next = head;
        slot->destroy = [](Slot* item) { delete static_cast<Value<T>*>(item); };
        head = slot;
        return slot->data;
    }
};
} // namespace dn2cpp_tls

#define DN2CPP_LOCAL_THREAD_VALUE(Type, name) \
    static char name##_identity; \
    Type& name = ::dn2cpp_tls::State::current().get<Type>(&name##_identity)
#else
#define DN2CPP_LOCAL_THREAD_VALUE(Type, name) static thread_local Type name{}
#endif

// File-local or class-static accessor. An inline member's local storage is
// shared across translation units, just like the former static data member.
#define DN2CPP_THREAD_SLOT(Type, name) \
    static inline Type& name() { DN2CPP_LOCAL_THREAD_VALUE(Type, slot); return slot; }
