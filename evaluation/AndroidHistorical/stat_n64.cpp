// Keep the target's N64 kernel ABI distinct from Bionic's public struct stat.
#include <sys/types.h>
#define stat N64KernelStat
#include <asm/stat.h>
#undef stat
#include <sys/stat.h>
#undef st_mtime
#undef st_mtime_nsec
#include <sys/syscall.h>
#include <cerrno>
#include <cstddef>
#include <cstdio>
#include <fcntl.h>
#include <unistd.h>

#if !defined(__mips__) || _MIPS_SIM != _MIPS_SIM_ABI64
#error This layout check requires MIPS N64
#endif

static_assert(sizeof(N64KernelStat) == 104 && offsetof(N64KernelStat, st_mode) == 24 &&
              offsetof(N64KernelStat, st_size) == 56, "Unexpected MIPS N64 UAPI");
static_assert(sizeof(struct stat) == 128 && offsetof(struct stat, st_mode) == 16 &&
              offsetof(struct stat, st_size) == 48, "Unexpected Bionic stat");

namespace {
struct FileInfo {
    uint64_t inode;
    int64_t size;
    mode_t mode;
    int64_t modified;
    uint32_t nanoseconds;
};

int read_info(int fd, const char* path, FileInfo& info) {
    N64KernelStat raw{};
    long result = path ? syscall(SYS_newfstatat, fd, path, &raw, 0)
                       : syscall(SYS_fstat, fd, &raw);
    if (result < 0) return -1;
    info = {raw.st_ino, raw.st_size, raw.st_mode, raw.st_mtime, raw.st_mtime_nsec};
    return 0;
}
} // namespace

bool check_n64(int fd, const char* path) {
    FileInfo a{}, b{};
    if (read_info(fd, nullptr, a) || read_info(AT_FDCWD, path, b)) return false;
    if (a.size != 2 || b.size != a.size || !S_ISREG(a.mode) || b.mode != a.mode ||
        a.inode != b.inode || a.modified != b.modified || a.nanoseconds != b.nanoseconds ||
        a.modified <= 0 || a.nanoseconds >= 1000000000) return false;
    if (read_info(-1, nullptr, a) != -1 || errno != EBADF || a.size != 2) return false;
    std::printf("kernel_stat=%zu mode_at=%zu size_at=%zu mtime_at=%zu mtime_width=%zu\n",
                sizeof(N64KernelStat), offsetof(N64KernelStat, st_mode), offsetof(N64KernelStat, st_size),
                offsetof(N64KernelStat, st_mtime), sizeof(N64KernelStat::st_mtime));
    std::puts("PASS N64 fstat newfstatat EBADF");
    return true;
}
