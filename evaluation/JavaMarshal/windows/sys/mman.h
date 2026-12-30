// Host test adapter for the bridge's anonymous pages and process-local semaphore.
#pragma once
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <cstdlib>
#define PROT_READ 1
#define PROT_WRITE 2
#define MAP_PRIVATE 1
#define MAP_ANONYMOUS 2
#define MAP_FAILED nullptr
inline void* mmap(void* address, size_t size, int prot, int mode, int fd, unsigned long long offset) {
    if (address || prot != (PROT_READ|PROT_WRITE) || mode != (MAP_PRIVATE|MAP_ANONYMOUS) || fd != -1 || offset) std::abort();
    return VirtualAlloc(nullptr,size,MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE);
}
inline int munmap(void* address, size_t) { return VirtualFree(address,0,MEM_RELEASE) ? 0 : -1; }
