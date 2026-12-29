// One managed program per Android process. The activity can be recreated
// while its worker thread and the managed runtime stay alive.
#include <jni.h>
#include <unistd.h>
#include <fcntl.h>
#include <atomic>
#include <climits>
#include <string>
#include <vector>

extern "C" int windaot_main(int argc, char** argv);

namespace {
std::atomic_flag entered = ATOMIC_FLAG_INIT;
std::atomic<JavaVM*> vm(nullptr);
jclass hostClass;
jclass stringClass;
jstring utf8;
jmethodID onOutput;
jmethodID fromBytes;

int fail(JNIEnv* env, const char* message)
{
    if (!env->ExceptionCheck()) {
        jclass type = env->FindClass("java/lang/IllegalStateException");
        if (type) env->ThrowNew(type, message);
    }
    return -1;
}

// JNI's GetStringUTFChars returns modified UTF-8. Use the Java charset
// converter for ordinary UTF-8, including supplementary characters.
bool readString(JNIEnv* env, jstring value, jmethodID getBytes, std::string& result)
{
    if (!value) return false;
    jbyteArray bytes = static_cast<jbyteArray>(env->CallObjectMethod(value, getBytes, utf8));
    if (env->ExceptionCheck() || !bytes) return false;
    jsize size = env->GetArrayLength(bytes);
    result.resize(static_cast<size_t>(size));
    if (size) env->GetByteArrayRegion(bytes, 0, size, reinterpret_cast<jbyte*>(&result[0]));
    env->DeleteLocalRef(bytes);
    return !env->ExceptionCheck() && result.find('\0') == std::string::npos;
}

struct Directory {
    // An Android app starts in "/" and can traverse it but SELinux
    // disallows reading the directory. fchdir only needs a path handle.
    const int fd = open(".", O_DIRECTORY | O_CLOEXEC | O_PATH);
    ~Directory() { if (fd >= 0) { fchdir(fd); close(fd); } }
};
}

// Called from the POSIX console PAL. A native loader without a Java VM
// retains the regular stdout/stderr behavior.
extern "C" bool windaot_android_console(int, const char* bytes, size_t count)
{
    JavaVM* current = vm.load(std::memory_order_acquire);
    if (!current || count > INT_MAX) return false;
    if (count == 0) return true;
    JNIEnv* env = nullptr;
    jint status = current->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6);
    bool attach = status == JNI_EDETACHED;
    if (attach) status = current->AttachCurrentThreadAsDaemon(&env, nullptr);
    if (status != JNI_OK) return false;
    bool sent = false;
    if (!env->ExceptionCheck()) {
        jsize size = static_cast<jsize>(count);
        jbyteArray data = env->NewByteArray(size);
        if (data) {
            env->SetByteArrayRegion(data, 0, size, reinterpret_cast<const jbyte*>(bytes));
            if (!env->ExceptionCheck()) {
                jobject text = env->NewObject(stringClass, fromBytes, data, utf8);
                if (text) {
                    env->CallStaticVoidMethod(hostClass, onOutput, text);
                    sent = !env->ExceptionCheck();
                    env->DeleteLocalRef(text);
                }
            }
            env->DeleteLocalRef(data);
        }
        // A failed notification must not leave the next managed call with
        // a pending exception. Fall back to the original console sink.
        if (env->ExceptionCheck()) env->ExceptionClear();
    }
    if (attach) current->DetachCurrentThread();
    return sent;
}

extern "C" JNIEXPORT jint JNICALL Java_org_windaot_host_MainActivity_nativeMain(
    JNIEnv* env, jclass host, jstring directory, jobjectArray args)
{
    if (entered.test_and_set()) return fail(env, "WindAOT already started in this process");
    try {
        JavaVM* current = nullptr;
        if (env->GetJavaVM(&current) != JNI_OK) return fail(env, "Cannot locate Java VM");
        // Only class and charset references are retained for process-wide
        // console callbacks. Never retain an Activity instance or JNIEnv.
        hostClass = static_cast<jclass>(env->NewGlobalRef(host));
        if (!hostClass) return fail(env, "Cannot retain host class");
        onOutput = env->GetStaticMethodID(host, "onOutput", "(Ljava/lang/String;)V");
        if (!onOutput) return fail(env, "Missing Android console callback");
        jclass type = env->FindClass("java/lang/String");
        if (!type) return fail(env, "Cannot locate Java String");
        stringClass = static_cast<jclass>(env->NewGlobalRef(type));
        if (!stringClass) return fail(env, "Cannot retain Java String class");
        jstring charset = env->NewStringUTF("UTF-8");
        if (!charset) return fail(env, "Cannot allocate charset name");
        utf8 = static_cast<jstring>(env->NewGlobalRef(charset));
        if (!utf8) return fail(env, "Cannot retain charset name");
        fromBytes = env->GetMethodID(type, "<init>", "([BLjava/lang/String;)V");
        if (!fromBytes) return fail(env, "Missing UTF-8 decoder");
        jmethodID getBytes = env->GetMethodID(type, "getBytes", "(Ljava/lang/String;)[B");
        if (!getBytes) return fail(env, "Missing UTF-8 encoder");
        std::string cwd;
        if (!readString(env, directory, getBytes, cwd) || cwd.empty() || cwd[0] != '/')
            return fail(env, "Expected an absolute app files directory");
        jsize count = args ? env->GetArrayLength(args) : 0;
        if (count == INT_MAX) return fail(env, "Too many program arguments");
        std::vector<std::string> strings(static_cast<size_t>(count) + 1);
        // Android launches an Activity, so there is no program argv[0].
        // Give managed option parsers the logical entry assembly name.
        strings[0] = cwd + "/@APP_NAME@.dll";
        for (jsize i = 0; i < count; ++i) {
            jstring value = static_cast<jstring>(env->GetObjectArrayElement(args, i));
            if (!readString(env, value, getBytes, strings[i + 1]))
                return fail(env, "Invalid program argument or embedded NUL");
            env->DeleteLocalRef(value);
        }
        std::vector<char*> argv;
        for (auto& s : strings) argv.push_back(&s[0]);
        argv.push_back(nullptr);
        Directory restore;
        if (restore.fd < 0) return fail(env, "Cannot save initial working directory");
        if (chdir(cwd.c_str()) != 0) return fail(env, "Cannot enter app files directory");
        vm.store(current, std::memory_order_release);
        return windaot_main(count + 1, argv.data());
    }
    catch (...) {
        return fail(env, "Uncaught native exception while running WindAOT");
    }
}
