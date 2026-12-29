#pragma once

// Desktop fixture only. Android link checks use the actual NDK header.
struct JNIEnv
{
    bool pending = false;
    bool raiseOnAcquire = false;
    bool ExceptionCheck() const { return pending; }
};

struct ANativeWindow;
struct ARect;
using jobject = ANativeWindow*;
enum { WINDOW_FORMAT_RGBA_8888 = 1 };
struct ANativeWindow_Buffer
{
    int width, height, stride, format;
    void* bits;
};

ANativeWindow* ANativeWindow_fromSurface(JNIEnv*, jobject);
void ANativeWindow_release(ANativeWindow*);
int ANativeWindow_getWidth(ANativeWindow*);
int ANativeWindow_getHeight(ANativeWindow*);
int ANativeWindow_getFormat(ANativeWindow*);
int ANativeWindow_lock(ANativeWindow*, ANativeWindow_Buffer*, ARect*);
int ANativeWindow_unlockAndPost(ANativeWindow*);
