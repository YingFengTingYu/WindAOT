// The Android UI thread owns the peers. They cannot escape their Activity
// lifecycle or form arbitrary Java/managed graphs. The importer checks this
// before the application is compiled.
#include "generated/windaot_activity.h"
#include "platform/android/dn2cpp_android_jni.h"
#include <memory>

namespace {
struct Peer {
    dn2cpp_android::GlobalRef<jobject> activity;
    intptr_t handle = 0;        // Strong GCHandle, released together with the global
    Peer* next = nullptr;

    Peer(JNIEnv* env, jobject instance) : activity(env, instance) {}
    ~Peer() {
        if (handle) dn2cpp_gchandle_internal_free(handle);
    }
};

struct Callback {
    JNIEnv* env;
    jclass bridge;
    jobject state;
    Peer* peer;
    Dn2CppObject* bundle;
    int event;
    bool bound;
    bool baseCalled;
};

// Only the thread that initialized the Java bridge can enter its callbacks.
thread_local bool started = false;
thread_local Peer* peers = nullptr;
thread_local Callback* current = nullptr;

struct CallbackScope {
    explicit CallbackScope(Callback& call) { current = &call; }
    ~CallbackScope() { current = nullptr; }
    CallbackScope(const CallbackScope&) = delete;
    CallbackScope& operator=(const CallbackScope&) = delete;
};

struct NativeError { const char* message; };

void check(bool valid, const char* message) {
    if (!valid) throw NativeError{message};
}

void fail(JNIEnv* env, const char* message) {
    if (env->ExceptionCheck()) return; // Propagate the original Java exception.
    jclass type = env->FindClass("java/lang/IllegalStateException");
    if (type) env->ThrowNew(type, message);
}

void report(JNIEnv* env, Dn2CppObject* exception) {
    if (env->ExceptionCheck()) return;
    try {
        auto* message = dn2cpp_exception_tostring(exception);
        if (!message) return fail(env, "WindAOT managed exception");
        jclass type = env->FindClass("java/lang/RuntimeException");
        if (!type) return;
        jmethodID ctor = env->GetMethodID(type, "<init>", "(Ljava/lang/String;)V");
        if (!ctor) return;
        jstring text = env->NewString(reinterpret_cast<const jchar*>(message->chars), message->length);
        if (!text) return;
        auto error = static_cast<jthrowable>(env->NewObject(type, ctor, text));
        if (error && !env->ExceptionCheck()) env->Throw(error);
    }
    catch (...) { fail(env, "WindAOT could not format a managed exception"); }
}

Peer** find(JNIEnv* env, jobject activity) {
    Peer** p = &peers;
    while (*p && !env->IsSameObject((*p)->activity.get(), activity)) p = &(*p)->next;
    return p;
}

Callback& receiver(Dn2CppObject* activity) {
    check(current && current->peer->handle && activity &&
        dn2cpp_gchandle_internal_get(current->peer->handle) == activity, "Invalid Activity receiver");
    return *current;
}
}

// A graphical Activity has no console view. Keep the ordinary PAL streams.
extern "C" bool windaot_android_console(int, const char*, size_t) { return false; }

void windaot_activity_retain(Dn2CppObject* activity) {
    check(current && activity && !current->peer->handle, "Activity is already active");
    current->peer->handle = dn2cpp_gchandle_internal_alloc(activity, 2); // GCHandleType.Normal
}

void windaot_bind_activity(Dn2CppObject* activity) {
    Callback& call = receiver(activity);
    // The framework has already constructed the Java receiver. Bind to this
    // existing peer before running the rest of the managed constructor.
    check(!call.bound, "Activity constructor called twice");
    call.bound = true;
}

void windaot_activity_borrow_state(Dn2CppObject* state) {
    check(current && current->state && state && !current->bundle, "Invalid saved state");
    current->bundle = state;
}

void windaot_activity_base_create(Dn2CppObject* activity, Dn2CppObject* state) {
    Callback& call = receiver(activity);
    check(call.bound && !call.event && !call.baseCalled && state == call.bundle && !!state == !!call.state,
        "Invalid Activity.onCreate invocation");
    JNIEnv* env = call.env;
    jclass base = env->FindClass("android/app/Activity");
    check(base, "Missing android.app.Activity");
    jmethodID method = env->GetMethodID(base, "onCreate", "(Landroid/os/Bundle;)V");
    check(method, "Missing Activity.onCreate");
    // A virtual call would re-enter our Java override.
    env->CallNonvirtualVoidMethod(call.peer->activity.get(), base, method, call.state);
    check(!env->ExceptionCheck(), "Activity.onCreate failed");
    call.baseCalled = true;
}

void windaot_activity_base_event(Dn2CppObject* activity, int event, const char* name) {
    Callback& call = receiver(activity);
    check(call.bound && event && call.event == event && !call.baseCalled, "Unexpected Activity base callback");
    JNIEnv* env = call.env;
    jclass base = env->FindClass("android/app/Activity");
    check(base, "Missing android.app.Activity");
    jmethodID method = env->GetMethodID(base, name, "()V");
    check(method, "Missing Activity lifecycle method");
    env->CallNonvirtualVoidMethod(call.peer->activity.get(), base, method);
    check(!env->ExceptionCheck(), "Activity base callback failed");
    call.baseCalled = true;
}

void windaot_activity_set_view(Dn2CppObject* activity, int32_t id) {
    Callback& call = receiver(activity);
    check(call.baseCalled, "Call the Activity base method before SetContentView");
    JNIEnv* env = call.env;
    jmethodID method = env->GetStaticMethodID(call.bridge, "setContentView", "(Landroid/app/Activity;I)V");
    check(method, "Missing resource binding");
    env->CallStaticVoidMethod(call.bridge, method, call.peer->activity.get(), static_cast<jint>(id));
    check(!env->ExceptionCheck(), "Activity.setContentView failed");
}

extern "C" JNIEXPORT void JNICALL Java_org_windaot_host_ActivityBridge_start(JNIEnv* env, jclass) {
    try {
        check(!started, "Activity runtime already started");
        windaot_activity_start();
        started = true;
    }
    catch (Dn2CppException& e) { report(env, e.obj); }
    catch (const NativeError& e) { fail(env, e.message); }
    catch (...) { fail(env, "WindAOT Activity startup failed"); }
}

extern "C" JNIEXPORT void JNICALL Java_org_windaot_host_ActivityBridge_create(
    JNIEnv* env, jclass bridge, jobject activity, jobject state) {
    if (!started || current || !activity || *find(env, activity)) {
        fail(env, "Unexpected Android Activity activation");
        return;
    }
    try {
        // Android need not call onDestroy when the managed constructor or
        // onCreate fails. Publish the two roots only after both succeed.
        std::unique_ptr<Peer> peer(new Peer(env, activity));
        check(!!peer->activity, "Could not retain the Activity");
        Callback call{env, bridge, state, peer.get(), nullptr, 0, false, false};
        CallbackScope scope(call);
        windaot_activity_create(state != nullptr);
        check(call.baseCalled && !env->ExceptionCheck(), "Activity did not call base.OnCreate");
        peer->next = peers;
        peers = peer.release();
        return;
    }
    catch (Dn2CppException& e) { report(env, e.obj); }
    catch (const NativeError& e) { fail(env, e.message); }
    catch (...) { fail(env, "WindAOT Activity activation failed"); }
}

extern "C" JNIEXPORT void JNICALL Java_org_windaot_host_ActivityBridge_lifecycle(
    JNIEnv* env, jclass bridge, jobject activity, jint event) {
    try {
        check(started && !current && activity, "Unexpected Android Activity callback");
        Peer* peer = *find(env, activity);
        check(peer && peer->handle, "Activity has no managed peer");
        Dn2CppObject* instance = dn2cpp_gchandle_internal_get(peer->handle);
        check(instance, "Activity peer is unavailable");
        Callback call{env, bridge, nullptr, peer, nullptr, event, true, false};
        CallbackScope scope(call);
        check(windaot_activity_dispatch(instance, event), "Unknown Activity event");
        check(call.baseCalled && !env->ExceptionCheck(), "Activity did not call its base method");
    }
    catch (Dn2CppException& e) { report(env, e.obj); }
    catch (const NativeError& e) { fail(env, e.message); }
    catch (...) { fail(env, "WindAOT Activity callback failed"); }
}

extern "C" JNIEXPORT void JNICALL Java_org_windaot_host_ActivityBridge_destroy(
    JNIEnv* env, jclass, jobject activity) {
    if (!started || current || !activity) {
        fail(env, "Unexpected Android Activity destruction");
        return;
    }
    Peer** entry = find(env, activity);
    if (!*entry) return;
    std::unique_ptr<Peer> peer(*entry);
    *entry = peer->next;
}
