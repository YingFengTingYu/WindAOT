#include "platform/dn2cpp_unix_abi.h"
#if defined(__APPLE__)
#include <sys/attr.h>
#include <unistd.h>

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
