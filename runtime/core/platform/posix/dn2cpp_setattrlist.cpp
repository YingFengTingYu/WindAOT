#include "platform/dn2cpp_unix_abi.h"
#if defined(__APPLE__)
#include <sys/attr.h>
#include <unistd.h>
#endif

// ======================= Darwin setattrlist bridge =========================

// Direct libc binding would misalign the attribute bitmap. Repack the
// managed fields for FileStatus.SetCreationTimeCore on Darwin.
extern "C" int32_t dn2cpp_setattrlist(
    const char* path, Dn2CppLibcAttrList* attrList, void* attrBuf,
    intptr_t attrBufSize, unsigned long options)
{
#if defined(__APPLE__)
    struct attrlist al;
    std::memset(&al, 0, sizeof(al));
    al.bitmapcount = (u_short)attrList->bitmapCount;
    al.reserved = (u_int16_t)attrList->reserved;
    al.commonattr = attrList->commonAttr;
    al.volattr = attrList->volAttr;
    al.dirattr = attrList->dirAttr;
    al.fileattr = attrList->fileAttr;
    al.forkattr = attrList->forkAttr;
    return ::setattrlist(path, &al, attrBuf, (size_t)attrBufSize, (unsigned int)options);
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
    struct attrlist al;
    std::memset(&al, 0, sizeof(al));
    al.bitmapcount = (u_short)attrList->bitmapCount;
    al.reserved = (u_int16_t)attrList->reserved;
    al.commonattr = attrList->commonAttr;
    al.volattr = attrList->volAttr;
    al.dirattr = attrList->dirAttr;
    al.fileattr = attrList->fileAttr;
    al.forkattr = attrList->forkAttr;
    return ::fsetattrlist(fd, &al, attrBuf, (size_t)attrBufSize, (unsigned int)options);
#else
    (void)fd; (void)attrList; (void)attrBuf; (void)attrBufSize; (void)options;
    errno = ENOTSUP;
    return -1;
#endif
}
