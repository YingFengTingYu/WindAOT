#include "platform/dn2cpp_unix_abi.h"
#if defined(__APPLE__)
#include <TargetConditionals.h>
#include <sys/attr.h>
#include <unistd.h>

// A modern SDK can advertise clonefile even for a pre-APFS deployment.
// Do not introduce a weak import that can be null on the actual device.
#if __has_include(<sys/clonefile.h>) && ( \
    (defined(__ENVIRONMENT_MAC_OS_X_VERSION_MIN_REQUIRED__) && __ENVIRONMENT_MAC_OS_X_VERSION_MIN_REQUIRED__ >= 101200) || \
    (defined(__ENVIRONMENT_IPHONE_OS_VERSION_MIN_REQUIRED__) && __ENVIRONMENT_IPHONE_OS_VERSION_MIN_REQUIRED__ >= 100000) || \
    (defined(__ENVIRONMENT_TV_OS_VERSION_MIN_REQUIRED__) && __ENVIRONMENT_TV_OS_VERSION_MIN_REQUIRED__ >= 100000) || \
    (defined(__ENVIRONMENT_WATCH_OS_VERSION_MIN_REQUIRED__) && __ENVIRONMENT_WATCH_OS_VERSION_MIN_REQUIRED__ >= 30000) || \
    (defined(TARGET_OS_VISION) && TARGET_OS_VISION))
#include <sys/clonefile.h>
#define DN2CPP_CAN_CLONEFILE 1
#endif

extern "C" int32_t dn2cpp_clonefile(const char* source, const char* destination, int32_t flags)
{
#if defined(DN2CPP_CAN_CLONEFILE)
    return ::clonefile(source, destination, static_cast<uint32_t>(flags));
#else
    (void)source; (void)destination; (void)flags;
    errno = ENOTSUP;
    return -1;
#endif
}

// The generated managed struct retains its two leading UInt16 fields.
// FileStatus uses both entry points to preserve birthtime across mtime changes.
static_assert(sizeof(Dn2CppLibcAttrList) == sizeof(struct attrlist)
                  && offsetof(Dn2CppLibcAttrList, commonAttr) == offsetof(struct attrlist, commonattr)
                  && offsetof(Dn2CppLibcAttrList, forkAttr) == offsetof(struct attrlist, forkattr),
              "Interop.libc.AttrList must match Darwin's attrlist");
#endif

extern "C" int32_t dn2cpp_setattrlist(
    const char* path, Dn2CppLibcAttrList* attrList, void* attrBuf,
    intptr_t attrBufSize, unsigned long options)
{
#if defined(__APPLE__)
    return ::setattrlist(path, attrList, attrBuf, static_cast<size_t>(attrBufSize),
                         static_cast<unsigned int>(options));
#else
    // The managed callers are Darwin-only; keep the symbol linkable elsewhere.
    (void)path; (void)attrList; (void)attrBuf; (void)attrBufSize; (void)options;
    errno = ENOTSUP;
    return -1;
#endif
}

extern "C" int32_t dn2cpp_fsetattrlist(
    int32_t fd, Dn2CppLibcAttrList* attrList, void* attrBuf,
    intptr_t attrBufSize, unsigned long options)
{
#if defined(__APPLE__)
    return ::fsetattrlist(fd, attrList, attrBuf, static_cast<size_t>(attrBufSize),
                         static_cast<unsigned int>(options));
#else
    (void)fd; (void)attrList; (void)attrBuf; (void)attrBufSize; (void)options;
    errno = ENOTSUP;
    return -1;
#endif
}
