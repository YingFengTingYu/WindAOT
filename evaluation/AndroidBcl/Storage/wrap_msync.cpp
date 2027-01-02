// Test link only. Match the marked view in Flush.cs and let all other calls through.
#include <cerrno>
#include <climits>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <dirent.h>
#include <fcntl.h>
#include <sys/mman.h>
#include <unistd.h>

extern "C" int __real_msync(void*, size_t, int);

static bool path_descriptor_is_private()
{
    DIR* directory = opendir("/proc/self/fd");
    if (!directory) return false;
    bool found = false;
    while (dirent* entry = readdir(directory))
    {
        if (entry->d_name[0] == '.') continue;
        int fd = std::atoi(entry->d_name);
        char link[40], path[PATH_MAX];
        std::snprintf(link, sizeof(link), "/proc/self/fd/%d", fd);
        ssize_t n = readlink(link, path, sizeof(path));
        const char suffix[] = ".wa-flush";
        if (n < static_cast<ssize_t>(sizeof(suffix) - 1)
            || std::memcmp(path + n - (sizeof(suffix) - 1), suffix, sizeof(suffix) - 1) != 0)
            continue;
        int flags = fcntl(fd, F_GETFD);
        found = flags >= 0 && (flags & FD_CLOEXEC) != 0;
        break;
    }
    closedir(directory);
    return found;
}

extern "C" int __wrap_msync(void* address, size_t size, int flags)
{
    if (size == 1741 && static_cast<unsigned char*>(address)[0] == 0x5a)
    {
        if (flags != (MS_SYNC | MS_INVALIDATE) || !path_descriptor_is_private())
        {
            std::fputs("Unexpected msync flags or missing close-on-exec descriptor\n", stderr);
            return 0; // Flush.cs requires a failure for this call.
        }
        errno = EIO;
        return -1;
    }
    return __real_msync(address, size, flags);
}
