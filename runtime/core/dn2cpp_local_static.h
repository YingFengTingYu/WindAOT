#pragma once

// Function-local dynamic initialization. Keep ordinary C++11 static storage
// and its GC visibility on all platforms, including XP LoadLibrary images.
#ifdef DN2CPP_WIN32_DLL_TLS
#include "platform/windows/dn2cpp_xp_static.h"
#else
#define DN2CPP_LOCAL_STATIC(Type, name, ...) static Type name = __VA_ARGS__
#define DN2CPP_LOCAL_DEFAULT(Type, name) static Type name
#define DN2CPP_LOCAL_DIRECT(Type, name, ...) static Type name{__VA_ARGS__}
#endif
