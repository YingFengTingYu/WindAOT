#include <cstdint>
#include <cstdio>
extern "C" int32_t SystemNative_LowLevelCrossProcessMutex_Size();
extern "C" int32_t SystemNative_LowLevelCrossProcessMutex_Init(void*);
extern "C" int32_t SystemNative_LowLevelCrossProcessMutex_Acquire(void*,int32_t);
extern "C" int32_t SystemNative_LowLevelCrossProcessMutex_Release(void*);
extern "C" int32_t SystemNative_LowLevelCrossProcessMutex_Destroy(void*);
extern "C" uint8_t SystemNative_LowLevelCrossProcessMutex_IsAbandoned(void*);
int main(){uint8_t dummy=0; int32_t e=0x1001c; if(SystemNative_LowLevelCrossProcessMutex_Size()!=1||SystemNative_LowLevelCrossProcessMutex_Init(&dummy)!=e||SystemNative_LowLevelCrossProcessMutex_Acquire(&dummy,1)!=e||SystemNative_LowLevelCrossProcessMutex_Release(&dummy)!=e||SystemNative_LowLevelCrossProcessMutex_Destroy(&dummy)!=e||SystemNative_LowLevelCrossProcessMutex_IsAbandoned(&dummy))return 1;puts("unsupported mutex PAL: matched upstream EINVAL");}
