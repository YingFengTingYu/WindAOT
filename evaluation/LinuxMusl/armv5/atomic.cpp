#include "dn2cpp_atomic_word.h"
#include <thread>
#include <cstdio>
Dn2CppAtomicWord<int> count{0};
int main() {
 static_assert(Dn2CppWordLockFree<int>::value,"32-bit lock-free");
 static_assert(Dn2CppWordLockFree<void*>::value,"pointer lock-free");
 std::thread a([]{for(int i=0;i<10000;i++) count.fetch_add(1);});
 std::thread b([]{for(int i=0;i<10000;i++) count.fetch_add(1);});
 a.join(); b.join();
 if(count.load()!=20000)return 1;
 int n=17;
 Dn2CppAtomicWord<int*> ptr{nullptr}; ptr.store(&n);
 if(ptr.exchange(nullptr)!=&n||ptr.load()!=nullptr)return 2;
 std::printf("word operations, two workers, count=%d, pointer=%zu\n",count.load(),sizeof(void*)); return 0;
}
