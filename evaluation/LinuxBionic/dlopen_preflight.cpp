#include <sys/cdefs.h>
#include <dlfcn.h>
#include <cstdio>
#include <thread>
int main(){int value=0;std::thread t([&]{void* h=dlopen("libprobe.so",RTLD_NOW);if(!h){puts(dlerror());return;}auto p=(int(*)())dlsym(h,"bionic_probe");if(p)value=p();dlclose(h);});t.join();printf("dlopen=%d\n",value);return value!=42;}
