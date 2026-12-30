#pragma once

#include <jni.h>

#ifdef __cplusplus
extern "C" {
#endif

// Choose one entry per process and keep the library loaded for its lifetime.
// Native hosts supply UTF-8 argv, including argv[0] and a final null pointer.
int windaot_main(int argc, char** argv);

// Register on a host class as a static native int method (String, String[]).
// The same class must define static void onOutput(String). Run on a worker.
JNIEXPORT jint JNICALL windaot_android_run(
    JNIEnv* env, jclass host, jstring directory, jobjectArray args);

#ifdef __cplusplus
}
#endif
