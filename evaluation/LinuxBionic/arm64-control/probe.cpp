#include <cstdio>
#include <thread>
#include <atomic>
#include <dlfcn.h>
#include <stdexcept>
#include <unistd.h>
#include <fcntl.h>
#include <sys/stat.h>
#include <cstring>
#include <sys/utsname.h>
int main(int argc,char**argv) {
  if (argc!=2) return 9;
  std::atomic<int> n{0}; std::thread t([&](){ pthread_attr_t a; if(pthread_getattr_np(pthread_self(),&a)==0){void *s=0;size_t z=0;if(pthread_attr_getstack(&a,&s,&z)==0&&s&&z)n++;pthread_attr_destroy(&a);} }); t.join();
  try { throw std::runtime_error("ok"); } catch (const std::runtime_error& e) { if (!strcmp(e.what(),"ok")) n++; }
  void* h=dlopen(argv[1],RTLD_NOW|RTLD_LOCAL); if(!h){fprintf(stderr,"dlopen: %s\n",dlerror());return 2;}
  int(*fn)(int)=reinterpret_cast<int(*)(int)>(dlsym(h,"windaot_bionic_probe")); if(!fn){fprintf(stderr,"dlsym: %s\n",dlerror());return 3;}
  int d=fn(-5); if(dlclose(h)!=0)return 4;
  struct utsname u; if(uname(&u)!=0)return 5;
  printf("thread_exception=%d ptr=%zu long=%zu dlopen=%d kernel=%s %s\n",(int)n,sizeof(void*),sizeof(long),d,u.sysname,u.release);
  return n==2&&d==42?0:6;
}
