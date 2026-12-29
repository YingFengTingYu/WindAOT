// Keep the target's N64 kernel ABI distinct from Bionic's public struct stat.
#include <sys/types.h>
#define stat N64KernelStat
#include <asm/stat.h>
#undef stat
#include "dn2cpp_posix_stat.h"
#undef st_mtime
#include <cerrno>
#include <cstddef>
#include <cstdio>
#include <cstring>
#include <unistd.h>

#if !defined(DN2CPP_ANDROID_N64_STAT)
#error This layout check requires MIPS N64
#endif

static_assert(sizeof(N64KernelStat) == 104 && offsetof(N64KernelStat, st_mode) == 24 &&
              offsetof(N64KernelStat, st_size) == 56, "Unexpected MIPS N64 UAPI");
static_assert(sizeof(struct stat) == 128 && offsetof(struct stat, st_mode) == 16 &&
              offsetof(struct stat, st_size) == 48, "Unexpected Bionic stat");

static bool same_time(const timespec& a, const timespec& b) {
    return a.tv_sec == b.tv_sec && a.tv_nsec == b.tv_nsec && a.tv_nsec >= 0 && a.tv_nsec < 1000000000;
}

bool check_n64(int fd, const char* path) {
    struct stat a{}, b{}, link{};
    if (dn2cpp_posix::fstat(fd, &a) || dn2cpp_posix::lstat(path, &b)) return false;
    if (a.st_size != 2 || b.st_size != a.st_size || !S_ISREG(a.st_mode) || b.st_mode != a.st_mode ||
        a.st_dev != b.st_dev || a.st_ino != b.st_ino || a.st_mtim.tv_sec <= 0 ||
        !same_time(a.st_atim, b.st_atim) || !same_time(a.st_mtim, b.st_mtim) ||
        !same_time(a.st_ctim, b.st_ctim)) return false;

    char name[64];
    std::snprintf(name, sizeof(name), "/proc/self/fd/%d", fd);
    if (dn2cpp_posix::stat(name, &b) || b.st_ino != a.st_ino || b.st_dev != a.st_dev ||
        !S_ISREG(b.st_mode) || dn2cpp_posix::lstat(name, &link) || !S_ISLNK(link.st_mode)) return false;

    unsigned char saved[sizeof(a)];
    std::memcpy(saved, &a, sizeof(a));
    if (dn2cpp_posix::fstat(-1, &a) != -1 || errno != EBADF || std::memcmp(saved, &a, sizeof(a)) ||
        dn2cpp_posix::stat("", &a) != -1 || errno != ENOENT || std::memcmp(saved, &a, sizeof(a)) ||
        dn2cpp_posix::lstat("", &a) != -1 || errno != ENOENT || std::memcmp(saved, &a, sizeof(a))) return false;
    std::printf("kernel_stat=%zu mode_at=%zu size_at=%zu mtime_at=%zu mtime_width=%zu\n",
                sizeof(N64KernelStat), offsetof(N64KernelStat, st_mode), offsetof(N64KernelStat, st_size),
                offsetof(N64KernelStat, st_mtime), sizeof(N64KernelStat::st_mtime));
    std::puts("PASS N64 PAL fstat stat lstat symlink EBADF ENOENT");
    return true;
}
