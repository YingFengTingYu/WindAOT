#include <sys/cdefs.h>
#include <pthread.h>
#include <cstdio>
#include <thread>
#include <atomic>
#include <string>
#include <stdexcept>
#ifndef __BIONIC__
#error wrong libc
#endif
#ifdef __ANDROID__
#error wrong application model
#endif
int main(){std::atomic<int> n{0};std::thread t([&]{pthread_attr_t a;void* stack;size_t size; if(pthread_getattr_np(pthread_self(),&a)==0 && pthread_attr_getstack(&a,&stack,&size)==0 && size>0)n++;pthread_attr_destroy(&a);});t.join();try{throw std::runtime_error("probe");}catch(std::exception const&e){if(std::string(e.what())=="probe")n++;} std::printf("%d/%zu/%zu\n",int(n),sizeof(void*),sizeof(long));return n!=2;}
