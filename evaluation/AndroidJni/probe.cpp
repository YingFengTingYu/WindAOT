#include "platform/android/dn2cpp_android_jni.h"
#include <cstdlib>
#include <thread>
#include <type_traits>

using namespace dn2cpp_android;

static_assert(!std::is_move_constructible<ScopedEnv>::value, "thread-bound environment");
static_assert(!std::is_copy_constructible<LocalFrame>::value, "unique frame");
static_assert(!std::is_copy_constructible<LocalRef<>>::value, "unique local");
static_assert(!std::is_copy_constructible<GlobalRef<>>::value, "unique global");
static_assert(!std::is_copy_constructible<WeakGlobalRef<>>::value, "unique weak global");

static void failed(const char* test, int line)
{
    std::fprintf(stderr, "JNI probe failed at %d: %s\n", line, test);
    std::abort();
}
#define TEST(x) do { if (!(x)) failed(#x, __LINE__); } while (0)

static jmethodID method(JNIEnv* env, jclass cls, const char* name, const char* signature)
{
    jmethodID id = env->GetStaticMethodID(cls, name, signature);
    TEST(id && !env->ExceptionCheck());
    return id;
}

static void weak_lifetime(JNIEnv* env, jclass cls)
{
    jmethodID fresh = method(env, cls, "fresh", "()Ljava/lang/Object;");
    jmethodID collect = method(env, cls, "collect", "()Z");
    jobject object = env->CallStaticObjectMethod(cls, fresh);
    TEST(!env->ExceptionCheck() && object);
    LocalRef<> source(env, object);
    WeakGlobalRef<> created(env, source.get());
    WeakGlobalRef<> weak = std::move(created);
    TEST(weak && !created);
    auto pin = weak.lock(env);
    TEST(pin && env->GetObjectRefType(pin.get()) == JNILocalRefType);
    source.reset();
    jboolean collected = env->CallStaticBooleanMethod(cls, collect);
    TEST(!env->ExceptionCheck() && !collected);
    pin.reset();
    for (int pass = 0; pass < 8 && !collected; ++pass)
    {
        collected = env->CallStaticBooleanMethod(cls, collect);
        TEST(!env->ExceptionCheck());
    }
    TEST(collected && !weak.lock(env) && !env->ExceptionCheck());
    env->DeleteWeakGlobalRef(weak.release());
    TEST(!weak);
}

extern "C" JNIEXPORT jobject JNICALL Java_JniProbe_refs(JNIEnv* env, jclass cls, jobject value)
{
    ScopedEnv invalid(nullptr);
    TEST(!invalid && invalid.status() == JNI_ERR);
    JavaVM* vm = java_vm(env);
    ScopedEnv borrowed(vm, AttachMode::Daemon);
    TEST(borrowed && borrowed.get() == env && !borrowed.attached_here());
    TEST(!LocalFrame(env, 0) && !GlobalRef<>(env, nullptr));
    weak_lifetime(env, cls);

    GlobalRef<> first(env, value);
    GlobalRef<> strong(env, cls);
    strong = std::move(first);
    TEST(!first && strong && env->GetObjectRefType(strong.get()) == JNIGlobalRefType);
    WeakGlobalRef<> weak;
    weak = WeakGlobalRef<>(env, strong.get());
    env->DeleteGlobalRef(strong.release());
    TEST(!strong);
    LocalFrame frame(env, 16);
    TEST(frame);
    LocalRef<> result = LocalRef<>::copy(env, cls);
    for (int i = 0; i < 512; ++i)
    {
        LocalRef<> next = weak.lock(env);
        TEST(next && env->IsSameObject(next.get(), value));
        result = std::move(next);
        TEST(!next);
    }
    LocalRef<> promoted(frame.pop(std::move(result)));
    TEST(!result && !frame && promoted && env->IsSameObject(promoted.get(), value));
    return promoted.release();
}

extern "C" JNIEXPORT void JNICALL Java_JniProbe_pending(JNIEnv* env, jclass, jthrowable marker)
{
    JavaVM* vm = java_vm(env);
    {
        ScopedEnv borrowed(vm);
        LocalFrame frame(env);
        auto local = LocalRef<jthrowable>::copy(env, marker);
        GlobalRef<jthrowable> global(env, marker);
        WeakGlobalRef<jthrowable> weak(env, marker);
        TEST(frame && local && global && weak);
        TEST(env->Throw(local.get()) == JNI_OK && borrowed.pending());
        TEST(!LocalFrame(env) && !GlobalRef<>(env, marker) && !weak.lock(env));
        TEST(!LocalRef<>::copy(env, marker));
        // Cleanup with a pending Throwable must leave it intact for Java.
    }
    TEST(env->ExceptionCheck());
}

struct Worker
{
    JavaVM* vm;
    GlobalRef<jclass> cls;
    WeakGlobalRef<jthrowable> marker;
    GlobalRef<jthrowable> error;
    jmethodID callback;
    jboolean daemon;

    void run()
    {
        void* current = nullptr;
        TEST(vm->GetEnv(&current, JNI_VERSION_1_6) == JNI_EDETACHED);
        {
            ScopedEnv scope(vm, daemon ? AttachMode::Daemon : AttachMode::Normal);
            TEST(scope && scope.status() == JNI_OK && scope.attached_here());
            {
                ScopedEnv inner(vm, daemon ? AttachMode::Normal : AttachMode::Daemon);
                TEST(inner && !inner.attached_here() && inner.get() == scope.get());
            }
            TEST(vm->GetEnv(&current, JNI_VERSION_1_6) == JNI_OK && current == scope.get());
            JNIEnv* env = scope.get();
            LocalFrame frame(env);
            auto arg = marker.lock(env);
            TEST(frame && arg);
            env->CallStaticVoidMethod(cls.get(), callback, arg.get(), daemon);
            TEST(scope.pending());
            TEST(!frame.pop(std::move(arg)) && !arg && !frame && scope.pending());
            // A native worker has no Java caller. Explicitly transfer ownership
            // to the joining thread and rethrow the same object there.
            LocalRef<jthrowable> thrown(env, env->ExceptionOccurred());
            TEST(thrown);
            env->ExceptionClear();
            error = GlobalRef<jthrowable>(env, thrown.get());
            TEST(error && !scope.pending());
        }
        TEST(vm->GetEnv(&current, JNI_VERSION_1_6) == JNI_EDETACHED);
        TEST(cls.reset() && marker.reset());
        TEST(vm->GetEnv(&current, JNI_VERSION_1_6) == JNI_EDETACHED);
    }
};

extern "C" JNIEXPORT void JNICALL Java_JniProbe_worker(JNIEnv* env, jclass cls, jthrowable marker, jboolean daemon)
{
    Worker worker{java_vm(env), GlobalRef<jclass>(env, cls), WeakGlobalRef<jthrowable>(env, marker), {},
                  method(env, cls, "callback", "(Ljava/lang/RuntimeException;Z)V"), daemon};
    TEST(worker.vm && worker.cls && worker.marker);
    try
    {
        std::thread thread(&Worker::run, &worker);
        thread.join();
    }
    catch (...) { failed("native worker", __LINE__); }
    TEST(worker.error && env->IsSameObject(worker.error.get(), marker));
    TEST(env->Throw(worker.error.get()) == JNI_OK);
}
