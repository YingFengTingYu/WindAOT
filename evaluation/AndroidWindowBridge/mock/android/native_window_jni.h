#pragma once
#include <jni.h>

// Use the surface probe's NDK types without its stand-in JNIEnv and jobject.
namespace mock
{
#include "../../../AndroidWindowSurface/mock/android/native_window_jni.h"
}
using mock::ANativeWindow;
using mock::ANativeWindow_Buffer;
using mock::WINDOW_FORMAT_RGBA_8888;
using mock::ANativeWindow_release;
using mock::ANativeWindow_getWidth;
using mock::ANativeWindow_getHeight;
using mock::ANativeWindow_getFormat;
using mock::ANativeWindow_lock;
using mock::ANativeWindow_unlockAndPost;

ANativeWindow* ANativeWindow_fromSurface(JNIEnv*, jobject);
