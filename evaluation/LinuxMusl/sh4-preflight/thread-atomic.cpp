#ifndef _GNU_SOURCE
#define _GNU_SOURCE
#endif
#include <atomic>
#include <cstdio>
#include <pthread.h>
#include <thread>
int main() {
  std::atomic<unsigned int> a(0);
  std::atomic<unsigned long long> b(0);
  int stack_error=-1;
  size_t size=0;
  std::thread t([&]{
    pthread_attr_t attr;
    void *stack=nullptr;
    stack_error=pthread_getattr_np(pthread_self(),&attr);
    if(!stack_error) {
      stack_error=pthread_attr_getstack(&attr,&stack,&size);
      pthread_attr_destroy(&attr);
    }
    for(int i=0;i<1000;++i) { a.fetch_add(1); b.fetch_add(2); }
  });
  for(int i=0;i<1000;++i) { a.fetch_add(1); b.fetch_add(2); }
  t.join();
  printf("ptr=%zu long=%zu a=%u b=%llu atomic32=%d atomic64=%d worker-stack=%d size=%zu\n",
         sizeof(void*),sizeof(long),a.load(),b.load(),a.is_lock_free(),b.is_lock_free(),stack_error,size);
  return a.load()!=2000 || b.load()!=4000 || stack_error!=0 || size==0;
}
