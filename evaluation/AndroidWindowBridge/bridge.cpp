#include <android/native_window_jni.h>
#include "platform/android/dn2cpp_android_jni.h"

#include <algorithm>
#include <array>
#include <cassert>
#include <cstdint>
#include <thread>
#include <vector>

extern "C" int32_t windaot_android_poll_event(void*, int32_t, void*, int32_t, int32_t);
extern "C" int32_t windaot_android_command(int32_t, int32_t, int32_t, void*, int32_t);
extern "C" int32_t windaot_android_present_rgba(int32_t, int32_t, void*, int32_t, int32_t, int32_t, int32_t);

// Single producer. Java waits for the worker before the next lifecycle event.
namespace mock
{
struct ANativeWindow
{
    int refs = 0, posts = 0;
    bool locked = false;
    std::array<uint8_t, 46> pixels;
} window;

void ANativeWindow_release(ANativeWindow* w)
{
    assert(w == &window && w->refs == 1 && !w->locked);
    --w->refs;
}

int ANativeWindow_getWidth(ANativeWindow*) { return 3; }
int ANativeWindow_getHeight(ANativeWindow*) { return 2; }
int ANativeWindow_getFormat(ANativeWindow*) { return WINDOW_FORMAT_RGBA_8888; }

int ANativeWindow_lock(ANativeWindow* w, ANativeWindow_Buffer* b, ARect*)
{
    assert(w->refs == 1 && !w->locked);
    w->locked = true;
    *b = {3, 2, 5, WINDOW_FORMAT_RGBA_8888, w->pixels.data() + 3};
    return 0;
}

int ANativeWindow_unlockAndPost(ANativeWindow* w)
{
    assert(w->locked);
    w->locked = false;
    ++w->posts;
    return 0;
}
}

ANativeWindow* ANativeWindow_fromSurface(JNIEnv* env, jobject surface)
{
    dn2cpp_android::LocalRef<jclass> type(env, env->FindClass("android/view/Surface"));
    assert(type && surface && env->IsInstanceOf(surface, type.get()) && !mock::window.refs);
    ++mock::window.refs;
    return &mock::window;
}

#define METHOD(name) Java_org_windaot_host_WindowActivity_##name

extern "C" JNIEXPORT jint JNICALL METHOD(references)(JNIEnv*, jclass)
{
    return mock::window.refs;
}

extern "C" JNIEXPORT jint JNICALL METHOD(present)(JNIEnv*, jclass, jint token, jint generation, jint length, jint width)
{
    uint8_t src[27];
    for (unsigned i = 0; i < sizeof src; ++i) src[i] = static_cast<uint8_t>(i + 1);
    auto& w = mock::window;
    w.pixels.fill(0xab);
    auto expected = w.pixels;
    int status = 0, posts = w.posts;
    std::thread([&] {
        status = windaot_android_present_rgba(token, generation, src, length, width, 2, 15);
    }).join();
    if (!status)
    {
        std::copy_n(src, 12, expected.begin() + 3);
        std::copy_n(src + 15, 12, expected.begin() + 23);
        ++posts;
    }
    assert(!w.locked && w.posts == posts && w.pixels == expected);
    return status;
}

extern "C" JNIEXPORT jint JNICALL METHOD(poll)(JNIEnv* env, jclass, jintArray header, jcharArray text, jint timeout)
{
    const jsize n = env->GetArrayLength(header), cap = env->GetArrayLength(text);
    std::vector<jint> words(n + 2, -101);
    std::vector<jchar> units(cap + 2, 0xbeef);
    const int status = windaot_android_poll_event(words.data() + 1, n, cap ? units.data() + 1 : nullptr, cap, timeout);
    assert(words.front() == -101 && words.back() == -101 && units.front() == 0xbeef && units.back() == 0xbeef);
    env->SetIntArrayRegion(header, 0, n, words.data() + 1);
    if (cap) env->SetCharArrayRegion(text, 0, cap, units.data() + 1);
    return status;
}

// Mirror the host's handoff of an exception from a freshly attached worker.
using dn2cpp_android::GlobalRef;
static thread_local GlobalRef<jthrowable>* failure;

extern "C" void windaot_android_callback_error(JNIEnv* env)
{
    assert(failure && !*failure && env->ExceptionCheck());
    dn2cpp_android::LocalRef<jthrowable> thrown(env, env->ExceptionOccurred());
    env->ExceptionClear();
    *failure = GlobalRef<jthrowable>(env, thrown.get());
    assert(*failure && !env->ExceptionCheck());
}

extern "C" JNIEXPORT jint JNICALL METHOD(command)(JNIEnv* env, jclass, jint token, jint command, jint request,
                                                 jstring text, jthrowable expected)
{
    const jsize len = text ? env->GetStringLength(text) : 0;
    std::vector<jchar> units(len);
    if (len) env->GetStringRegion(text, 0, len, units.data());
    JavaVM* vm = dn2cpp_android::java_vm(env);
    assert(vm);
    int status = 0;
    GlobalRef<jthrowable> error;
    std::thread([&] {
        void* unused = nullptr;
        assert(vm->GetEnv(&unused, JNI_VERSION_1_6) == JNI_EDETACHED);
        failure = &error;
        status = windaot_android_command(token, command, request, len ? units.data() : nullptr, len);
        failure = nullptr;
        assert(vm->GetEnv(&unused, JNI_VERSION_1_6) == JNI_EDETACHED);
    }).join();
    assert(env->IsSameObject(expected, error.get()));
    return status;
}
