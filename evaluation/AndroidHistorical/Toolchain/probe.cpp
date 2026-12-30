#include <jni.h>
#include <stdexcept>
#include "dn2cpp_process_architecture.h"

#ifndef DN2CPP_ANDROID_JNI
#error Missing JNI host configuration
#endif

extern "C" __attribute__((used, section(".windabi"), visibility("default")))
const unsigned char windaot_profile[] = {
    DN2CPP_PROCESS_ARCHITECTURE_ID, __ANDROID_API__, sizeof(void *),
    __BYTE_ORDER__ == __ORDER_LITTLE_ENDIAN__
};

static long long counter;
static thread_local int calls;

extern "C" JNIEXPORT jlong JNICALL Java_org_windaot_Probe_increment(JNIEnv *, jclass, jlong amount)
{
    try {
        if (amount < 0)
            throw std::runtime_error("negative");
        ++calls;
        return __atomic_add_fetch(&counter, amount, __ATOMIC_SEQ_CST);
    } catch (const std::exception &) {
        return -calls;
    }
}
