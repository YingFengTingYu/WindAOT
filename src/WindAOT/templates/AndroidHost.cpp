// One managed program per Android process. The activity can be recreated
// while its worker thread and the managed runtime stay alive.
#include "AndroidHost.h"
#include "platform/android/dn2cpp_android_jni.h"
#include <unistd.h>
#include <fcntl.h>
#include <atomic>
#include <climits>
#include <condition_variable>
#include <mutex>
#include <string>
#include <vector>

using namespace dn2cpp_android;

namespace {
std::atomic_flag entered = ATOMIC_FLAG_INIT;

int fail(JNIEnv* env, const char* message)
{
    if (!env->ExceptionCheck()) {
        LocalRef<jclass> type(env, env->FindClass("java/lang/IllegalStateException"));
        if (type) env->ThrowNew(type.get(), message);
    }
    return -1;
}

struct Console;
std::mutex gate;
std::condition_variable idle;
Console* published = nullptr;

// Owned by nativeMain. Only the VM, global references and immutable method
// IDs cross threads. No Activity instance or callback JNIEnv is retained.
struct Console {
    JavaVM* vm;
    GlobalRef<jclass> host, stringClass;
    GlobalRef<jstring> utf8;
    jmethodID onOutput, fromBytes;
    size_t writers = 0;
    bool failed = false;
    GlobalRef<jthrowable> error;
    std::vector<GlobalRef<jthrowable>> additional;

    bool write(JNIEnv* env, const char* bytes, jsize size)
    {
        LocalRef<jbyteArray> data(env, env->NewByteArray(size));
        if (!data) return false;
        env->SetByteArrayRegion(data.get(), 0, size, reinterpret_cast<const jbyte*>(bytes));
        if (env->ExceptionCheck()) return false;
        jobject value = env->NewObject(stringClass.get(), fromBytes, data.get(), utf8.get());
        if (env->ExceptionCheck() || !value) return false;
        LocalRef<> text(env, value);
        env->CallStaticVoidMethod(host.get(), onOutput, text.get());
        return !env->ExceptionCheck();
    }

    void capture(JNIEnv* env)
    {
        // Save the original object before clearing. NewGlobalRef is illegal
        // while an exception is pending. Keep the result until nativeMain exits.
        LocalRef<jthrowable> thrown(env, env->ExceptionOccurred());
        if (thrown) env->ExceptionClear();
        GlobalRef<jthrowable> saved(env, thrown.get());
        {
            std::lock_guard<std::mutex> lock(gate);
            published = nullptr;
            failed = true;
            if (saved) {
                if (!error) {
                    error = std::move(saved);
                    return;
                }
                try {
                    additional.push_back(std::move(saved));
                    return;
                } catch (...) {
                    // Fall through to the diagnostic on native allocation failure.
                }
            }
        }
        std::fputs("WindAOT: cannot retain Android console exception\n", stderr);
        if (thrown && !env->ExceptionCheck()) env->Throw(thrown.get());
    }

    void propagate(JNIEnv* env)
    {
        if (env->ExceptionCheck()) {
            std::fputs("WindAOT: existing Java exception takes precedence over console failure\n", stderr);
            return;
        }
        if (!error) {
            fail(env, "Cannot retain Android console exception");
            return;
        }
        if (!additional.empty()) {
#if !defined(__ANDROID__) || __ANDROID_API__ >= 19
            LocalRef<jclass> type(env, env->GetObjectClass(error.get()));
            jmethodID add = type ? env->GetMethodID(type.get(), "addSuppressed", "(Ljava/lang/Throwable;)V") : nullptr;
            if (add) {
                for (const auto& other : additional) {
                    if (!env->IsSameObject(error.get(), other.get()))
                        env->CallVoidMethod(error.get(), add, other.get());
                    if (env->ExceptionCheck()) break;
                }
            }
            if (env->ExceptionCheck()) {
                // This exception can only come from adding suppressed errors.
                // Diagnose it and deliver the original callback failure.
                std::fputs("WindAOT: cannot add suppressed console exception\n", stderr);
                env->ExceptionClear();
            }
#else
            std::fputs("WindAOT: multiple Android console callbacks failed\n", stderr);
#endif
        }
        if (env->Throw(error.get()) != JNI_OK) fail(env, "Cannot deliver Android console exception");
    }
};

// Stop admission before draining callbacks, including on C++ unwinding.
// Never hold the gate during JNI calls. Java can re-enter the console.
struct Publication {
    JNIEnv* caller;
    Console& console;
    Publication(JNIEnv* env, Console& state) : caller(env), console(state)
    {
        std::lock_guard<std::mutex> lock(gate);
        published = &console;
    }
    Publication(const Publication&) = delete;
    Publication& operator=(const Publication&) = delete;
    ~Publication()
    {
        std::unique_lock<std::mutex> lock(gate);
        published = nullptr;
        idle.wait(lock, [this] { return console.writers == 0; });
        lock.unlock();
        if (console.failed) console.propagate(caller);
    }
};

struct Writer {
    Console* console;
    Writer()
    {
        std::lock_guard<std::mutex> lock(gate);
        console = published;
        if (console) ++console->writers;
    }
    Writer(const Writer&) = delete;
    Writer& operator=(const Writer&) = delete;
    ~Writer()
    {
        if (!console) return;
        std::lock_guard<std::mutex> lock(gate);
        if (--console->writers == 0 && !published) idle.notify_one();
    }
};

// JNI's GetStringUTFChars returns modified UTF-8. Use the Java charset
// converter for ordinary UTF-8, including supplementary characters.
bool readString(JNIEnv* env, jstring value, jmethodID getBytes, jstring utf8, std::string& result)
{
    if (!value) return false;
    auto raw = static_cast<jbyteArray>(env->CallObjectMethod(value, getBytes, utf8));
    if (env->ExceptionCheck() || !raw) return false;
    LocalRef<jbyteArray> bytes(env, raw);
    jsize size = env->GetArrayLength(bytes.get());
    if (env->ExceptionCheck()) return false;
    result.resize(static_cast<size_t>(size));
    if (size) env->GetByteArrayRegion(bytes.get(), 0, size, reinterpret_cast<jbyte*>(&result[0]));
    return !env->ExceptionCheck() && result.find('\0') == std::string::npos;
}

struct Directory {
    // An Android app starts in "/" and can traverse it but SELinux
    // disallows reading the directory. fchdir only needs a path handle.
    const int fd = open(".", O_DIRECTORY | O_CLOEXEC | O_PATH);
    ~Directory()
    {
        if (fd < 0) return;
        if (fchdir(fd) != 0) std::perror("WindAOT: cannot restore working directory");
        close(fd);
    }
};
}

// Called from the POSIX console PAL. A native loader without a Java VM
// retains the regular stdout/stderr behavior.
extern "C" bool windaot_android_console(int, const char* bytes, size_t count)
{
    Writer writer;
    Console* console = writer.console;
    if (!console || count > INT_MAX || (!bytes && count)) return false;
    if (count == 0) return true;
    ScopedEnv scope(console->vm, AttachMode::Daemon);
    if (!scope || scope.pending()) return false;
    bool sent = console->write(scope.get(), bytes, static_cast<jsize>(count));
    if (scope.pending()) console->capture(scope.get());
    return sent;
}

// Other host callbacks share the nativeMain error channel. The caller has
// already checked that no exception was pending before invoking Java.
extern "C" void windaot_android_callback_error(JNIEnv* env)
{
    if (!env->ExceptionCheck()) return;
    Writer writer;
    if (writer.console) {
        writer.console->capture(env);
        return;
    }
    // A late callback has no live return path to the original Java caller.
    std::fputs("WindAOT: Android callback after shutdown\n", stderr);
    env->ExceptionDescribe();
    env->ExceptionClear();
}

extern "C" JNIEXPORT jint JNICALL windaot_android_run(
    JNIEnv* env, jclass host, jstring directory, jobjectArray args)
{
    if (!env || env->ExceptionCheck()) return -1;
    if (!host) return fail(env, "Missing Android host class");
    if (entered.test_and_set()) return fail(env, "WindAOT already started in this process");
    try {
        Console console;
        console.vm = java_vm(env);
        if (!console.vm) return fail(env, "Cannot locate Java VM");
        console.host = GlobalRef<jclass>(env, host);
        if (!console.host) return fail(env, "Cannot retain host class");
        console.onOutput = env->GetStaticMethodID(host, "onOutput", "(Ljava/lang/String;)V");
        if (!console.onOutput) return fail(env, "Missing Android console callback");
        LocalRef<jclass> type(env, env->FindClass("java/lang/String"));
        if (!type) return fail(env, "Cannot locate Java String");
        console.stringClass = GlobalRef<jclass>(env, type.get());
        if (!console.stringClass) return fail(env, "Cannot retain Java String class");
        LocalRef<jstring> charset(env, env->NewStringUTF("UTF-8"));
        if (!charset) return fail(env, "Cannot allocate charset name");
        console.utf8 = GlobalRef<jstring>(env, charset.get());
        if (!console.utf8) return fail(env, "Cannot retain charset name");
        console.fromBytes = env->GetMethodID(type.get(), "<init>", "([BLjava/lang/String;)V");
        if (!console.fromBytes) return fail(env, "Missing UTF-8 decoder");
        jmethodID getBytes = env->GetMethodID(type.get(), "getBytes", "(Ljava/lang/String;)[B");
        if (!getBytes) return fail(env, "Missing UTF-8 encoder");
        std::string cwd;
        if (!readString(env, directory, getBytes, charset.get(), cwd) || cwd.empty() || cwd[0] != '/')
            return fail(env, "Expected an absolute app files directory");
        jsize count = args ? env->GetArrayLength(args) : 0;
        if (env->ExceptionCheck()) return -1;
        if (count == INT_MAX) return fail(env, "Too many program arguments");
        std::vector<std::string> strings(static_cast<size_t>(count) + 1);
        // Android launches an Activity, so there is no program argv[0].
        // Give managed option parsers the logical entry assembly name.
        strings[0] = cwd + "/@APP_NAME@.dll";
        for (jsize i = 0; i < count; ++i) {
            auto raw = static_cast<jstring>(env->GetObjectArrayElement(args, i));
            if (env->ExceptionCheck()) return -1;
            LocalRef<jstring> value(env, raw);
            if (!readString(env, value.get(), getBytes, charset.get(), strings[i + 1]))
                return fail(env, "Invalid program argument or embedded NUL");
        }
        std::vector<char*> argv;
        for (auto& s : strings) argv.push_back(&s[0]);
        argv.push_back(nullptr);
        Directory restore;
        if (restore.fd < 0) return fail(env, "Cannot save initial working directory");
        if (chdir(cwd.c_str()) != 0) return fail(env, "Cannot enter app files directory");
        Publication publication(env, console);
        return windaot_main(count + 1, argv.data());
    }
    catch (...) {
        return fail(env, "Uncaught native exception while running WindAOT");
    }
}

extern "C" JNIEXPORT jint JNICALL Java_org_windaot_host_MainActivity_nativeMain(
    JNIEnv* env, jclass host, jstring directory, jobjectArray args)
{
    return windaot_android_run(env, host, directory, args);
}
