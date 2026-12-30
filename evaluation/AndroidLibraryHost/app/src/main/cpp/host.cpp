#include <android/log.h>
#include <android/input.h>
#include <android/looper.h>
#include <android/native_activity.h>
#include <dlfcn.h>
#include <jni.h>
#include <pthread.h>
#include <stdint.h>

namespace {
const char tag[] = "LibraryHost";
enum Event { Create = 1, Resume, Pause, Destroy };
const char* const names[] = { "", "create", "resume", "pause", "destroy" };
using GameEvent = int32_t (*)(int32_t);
pthread_once_t once = PTHREAD_ONCE_INIT;
GameEvent game_event = nullptr;

void* symbol(void* library, const char* name) {
    dlerror();
    void* address = dlsym(library, name);
    const char* error = dlerror();
    if (!address || error) {
        __android_log_print(ANDROID_LOG_ERROR, tag, "FAIL %s: %s", name, error ? error : "null");
        return nullptr;
    }
    return address;
}

bool initialize(void* library) {
#if NATIVE_AOT
    // Official NativeAOT handles runtime startup at the exported entry point.
    (void)library;
#else
    using Init = int32_t (*)();
    auto init = reinterpret_cast<Init>(symbol(library, "windaot_runtime_init"));
    if (!init) return false;
    // The second call probes idempotence. Normal hosts only need the first.
    for (int i = 0; i < 2; ++i) {
        int32_t result = init();
        if (result != 0) {
            __android_log_print(ANDROID_LOG_ERROR, tag, "FAIL runtime init %d", result);
            return false;
        }
    }
#endif
    return true;
}

void load_game() {
    // Intentionally retain the loader reference for the lifetime of this process.
    void* library = dlopen("libgame.so", RTLD_NOW | RTLD_LOCAL);
    if (!library) {
        __android_log_print(ANDROID_LOG_ERROR, tag, "FAIL dlopen: %s", dlerror());
        return;
    }
    auto callback = reinterpret_cast<GameEvent>(symbol(library, "game_event"));
    if (callback && initialize(library)) game_event = callback;
}

bool send_event(JNIEnv* env, const char* source, int32_t kind) {
    if (env->ExceptionCheck() || kind < Create || kind > Destroy) return false;
    pthread_once(&once, load_game);
    if (!game_event || env->ExceptionCheck()) return false;
    int32_t sequence = game_event(kind);
    if (sequence <= 0 || env->ExceptionCheck()) {
        __android_log_print(ANDROID_LOG_ERROR, tag, "FAIL %s %s result=%d", source, names[kind], sequence);
        return false;
    }
    __android_log_print(ANDROID_LOG_INFO, tag, "%s %s seq=%d", source, names[kind], sequence);
    return true;
}

// NativeActivity forwards key events to its native queue. A host with no
// renderer still has to acknowledge them so Back can close the Activity.
int process_input(int, int, void* data) {
    auto* activity = static_cast<ANativeActivity*>(data);
    auto* queue = static_cast<AInputQueue*>(activity->instance);
    AInputEvent* event = nullptr;
    while (queue && AInputQueue_getEvent(queue, &event) >= 0) {
        if (AInputQueue_preDispatchEvent(queue, event)) continue;
        bool back = AInputEvent_getType(event) == AINPUT_EVENT_TYPE_KEY &&
                    AKeyEvent_getKeyCode(event) == AKEYCODE_BACK;
        bool finish = back && AKeyEvent_getAction(event) == AKEY_EVENT_ACTION_UP &&
                      !(AKeyEvent_getFlags(event) & AKEY_EVENT_FLAG_CANCELED);
        AInputQueue_finishEvent(queue, event, back ? 1 : 0);
        if (finish) ANativeActivity_finish(activity);
    }
    return 1;
}

bool notify(ANativeActivity* activity, Event kind) {
    if (send_event(activity->env, "native", kind)) return true;
    if (kind != Destroy && !activity->env->ExceptionCheck()) ANativeActivity_finish(activity);
    return false;
}
}

extern "C" JNIEXPORT jboolean JNICALL
Java_org_windaot_libraryhost_MainActivity_dispatch(JNIEnv* env, jclass, jint kind) {
    return send_event(env, "java", kind) ? JNI_TRUE : JNI_FALSE;
}

extern "C" JNIEXPORT void ANativeActivity_onCreate(ANativeActivity* activity, void*, size_t) {
    if (!notify(activity, Create)) return;
    activity->callbacks->onInputQueueCreated = [](ANativeActivity* a, AInputQueue* queue) {
        a->instance = queue;
        AInputQueue_attachLooper(queue, ALooper_forThread(), ALOOPER_POLL_CALLBACK, process_input, a);
    };
    activity->callbacks->onInputQueueDestroyed = [](ANativeActivity* a, AInputQueue* queue) {
        AInputQueue_detachLooper(queue);
        a->instance = nullptr;
    };
    activity->callbacks->onResume = [](ANativeActivity* a) { notify(a, Resume); };
    activity->callbacks->onPause = [](ANativeActivity* a) { notify(a, Pause); };
    activity->callbacks->onDestroy = [](ANativeActivity* a) { notify(a, Destroy); };
}
