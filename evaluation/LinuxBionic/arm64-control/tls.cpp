#include <cstdio>
#include <thread>
alignas(64) thread_local volatile int a=1;
int main(){int b=0;std::thread t([&]{a=7;b=a;});t.join();printf("%d %d\n",(int)a,b);return a==1&&b==7?0:1;}
