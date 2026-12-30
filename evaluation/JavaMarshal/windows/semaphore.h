// Host test adapter for the bridge's anonymous pages and process-local semaphore.
#pragma once
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <cstdlib>
struct sem_t { HANDLE h; };
inline int sem_init(sem_t* s, int shared, unsigned value) {
  if (shared) return -1;
  s->h=CreateSemaphoreW(nullptr,value,LONG_MAX,nullptr); return s->h?0:-1;
}
inline int sem_post(sem_t* s){return ReleaseSemaphore(s->h,1,nullptr)?0:-1;}
inline int sem_wait(sem_t* s){return WaitForSingleObject(s->h,INFINITE)==WAIT_OBJECT_0?0:-1;}
