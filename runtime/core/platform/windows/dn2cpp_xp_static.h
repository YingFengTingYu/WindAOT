#pragma once

#include <memory>
#include <mutex>

namespace dn2cpp_xp
{
// v141 can emit a first-use store even for a local constexpr-constructed
// once_flag. Create the flag at image startup before any native caller.
template<class Init> struct LocalGuard
{
    static std::once_flag once;
};
template<class Init> std::once_flag LocalGuard<Init>::once;

// MSVC's implicit thread-safe guard uses the static TLS epoch, unavailable
// after LoadLibrary on XP. With /Zc:threadSafeInit- even a second reader of
// a pointer can race the first construction. Publish its address only after
// initialization. Each lambda has its own type and therefore its own guard.
template<class Init>
auto local_static(Init init) -> decltype(init())
{
    static decltype(init()) address = nullptr;
    std::call_once(LocalGuard<Init>::once, [&] { address = init(); });
    return address;
}
} // namespace dn2cpp_xp

#define DN2CPP_XP_LOCAL(Type, name, ...) \
    auto& name = *::dn2cpp_xp::local_static([&] { \
        static Type instance __VA_ARGS__; \
        return std::addressof(instance); \
    })
#define DN2CPP_LOCAL_STATIC(Type, name, ...) DN2CPP_XP_LOCAL(Type, name, = __VA_ARGS__)
#define DN2CPP_LOCAL_DEFAULT(Type, name) DN2CPP_XP_LOCAL(Type, name, )
#define DN2CPP_LOCAL_DIRECT(Type, name, ...) DN2CPP_XP_LOCAL(Type, name, {__VA_ARGS__})
