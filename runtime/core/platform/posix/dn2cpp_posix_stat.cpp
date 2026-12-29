#include "dn2cpp_posix_stat.h"

#if defined(DN2CPP_ANDROID_N64_STAT)
// The NDK r16b static Bionic wrappers pass the public buffer directly to the
// kernel. Follow arch-mips64/bionic/stat.cpp: receive the N64 kernel layout
// first, then translate to the LP64 Bionic layout. Keep UAPI names local.
#include <cerrno>
#include <cstddef>
#include <fcntl.h>
#include <sys/syscall.h>
#include <unistd.h>

#undef st_atime
#undef st_atime_nsec
#undef st_mtime
#undef st_mtime_nsec
#undef st_ctime
#undef st_ctime_nsec
#define stat Dn2CppN64KernelStat
#include <asm/stat.h>
#undef stat

static_assert(sizeof(void*) == 8 && sizeof(off_t) == 8 && sizeof(time_t) == 8 &&
              sizeof(struct stat) == 128 && offsetof(struct stat, st_mode) == 16 &&
              offsetof(struct stat, st_size) == 48 && offsetof(struct stat, st_mtim) == 88,
              "Unexpected Android N64 Bionic stat ABI");
static_assert(sizeof(Dn2CppN64KernelStat) == 104 && offsetof(Dn2CppN64KernelStat, st_mode) == 24 &&
              offsetof(Dn2CppN64KernelStat, st_size) == 56 && offsetof(Dn2CppN64KernelStat, st_mtime) == 72,
              "Unexpected Linux N64 kernel stat ABI");

namespace dn2cpp_posix
{
static int read_stat(int fd, const char* path, int flags, bool by_fd, struct stat* out)
{
    if (out == nullptr)
    {
        errno = EFAULT;
        return -1;
    }

    Dn2CppN64KernelStat raw{};
    long result = by_fd ? syscall(SYS_fstat, fd, &raw)
                        : syscall(SYS_newfstatat, fd, path, &raw, flags);
    if (result < 0)
        return -1;

    struct stat st{};
    st.st_dev = raw.st_dev;
    st.st_ino = raw.st_ino;
    st.st_mode = raw.st_mode;
    st.st_nlink = raw.st_nlink;
    st.st_uid = raw.st_uid;
    st.st_gid = raw.st_gid;
    st.st_rdev = raw.st_rdev;
    st.st_size = raw.st_size;
    st.st_blksize = raw.st_blksize;
    st.st_blocks = raw.st_blocks;
    st.st_atim.tv_sec = raw.st_atime;
    st.st_atim.tv_nsec = raw.st_atime_nsec;
    st.st_mtim.tv_sec = raw.st_mtime;
    st.st_mtim.tv_nsec = raw.st_mtime_nsec;
    st.st_ctim.tv_sec = raw.st_ctime;
    st.st_ctim.tv_nsec = raw.st_ctime_nsec;
    *out = st;
    return 0;
}

int fstat(int fd, struct stat* out)
{
    return read_stat(fd, nullptr, 0, true, out);
}

int stat(const char* path, struct stat* out)
{
    return read_stat(AT_FDCWD, path, 0, false, out);
}

int lstat(const char* path, struct stat* out)
{
    return read_stat(AT_FDCWD, path, AT_SYMLINK_NOFOLLOW, false, out);
}
}
#endif
