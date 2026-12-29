#pragma once

#include <sys/stat.h>

#if defined(__ANDROID__) && defined(__BIONIC__) && defined(__mips__)
#include <asm/sgidefs.h>
#if defined(_MIPS_SIM) && _MIPS_SIM == _MIPS_SIM_ABI64
#define DN2CPP_ANDROID_N64_STAT 1
#endif
#endif

namespace dn2cpp_posix
{
#if defined(DN2CPP_ANDROID_N64_STAT)
int fstat(int fd, struct stat* out);
int stat(const char* path, struct stat* out);
int lstat(const char* path, struct stat* out);
#else
using ::fstat;
using ::stat;
using ::lstat;
#endif
}
