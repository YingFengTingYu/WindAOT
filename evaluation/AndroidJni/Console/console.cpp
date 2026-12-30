// Stand in for the generated program only. The JNI host itself is the product template.
#include <chrono>
#include <climits>
#include <condition_variable>
#include <cstdio>
#include <cstdlib>
#include "AndroidHost.h"
#include <mutex>
#include <string>
#include <thread>
#include <unistd.h>

extern "C" bool windaot_android_console(int, const char*, size_t);

namespace {
std::mutex gate;
std::condition_variable started;
bool inCallback = false;
std::thread outstanding;
JavaVM* vm = nullptr;

void check(bool ok, int line)
{
    if (ok) return;
    std::fprintf(stderr, "console probe failed on line %d\n", line);
    std::abort();
}
#define TEST(condition) check((condition), __LINE__)

bool send(const std::string& text)
{
    return windaot_android_console(1, text.data(), text.size());
}

bool detached()
{
    void* current = nullptr;
    return vm->GetEnv(&current, JNI_VERSION_1_6) == JNI_EDETACHED;
}

std::string cwd()
{
    char path[PATH_MAX];
    TEST(getcwd(path, sizeof(path)) != nullptr);
    return path;
}
}

// A separate app chooses the class and the method name. Its class loader
// doesn't contain the generated MainActivity.
extern "C" JNIEXPORT void JNICALL Java_example_embed_Embedded_bind(JNIEnv* env, jclass owner)
{
    TEST(env->GetJavaVM(&vm) == JNI_OK);
    char name[] = "launch";
    char signature[] = "(Ljava/lang/String;[Ljava/lang/String;)I";
    JNINativeMethod method = { name, signature, reinterpret_cast<void*>(windaot_android_run) };
    TEST(env->RegisterNatives(owner, &method, 1) == JNI_OK);
}

extern "C" JNIEXPORT jboolean JNICALL Java_org_windaot_host_MainActivity_live(JNIEnv*, jclass)
{
    return windaot_android_console(1, nullptr, 0);
}

extern "C" JNIEXPORT void JNICALL Java_org_windaot_host_MainActivity_entered(JNIEnv*, jclass)
{
    std::lock_guard<std::mutex> lock(gate);
    inCallback = true;
    started.notify_one();
}

extern "C" JNIEXPORT void JNICALL Java_org_windaot_host_MainActivity_nested(JNIEnv* env, jclass, jthrowable marker)
{
    TEST(send("reentrant"));
    TEST(env->Throw(marker) == JNI_OK);
    TEST(!send("unexpected") && env->ExceptionCheck());
}

extern "C" JNIEXPORT jstring JNICALL Java_org_windaot_host_MainActivity_position(JNIEnv* env, jclass)
{
    if (outstanding.joinable()) outstanding.join();
    TEST(env->GetJavaVM(&vm) == JNI_OK);
    TEST(!send("unpublished"));
    return env->NewStringUTF(cwd().c_str());
}

extern "C" int windaot_main(int argc, char** argv)
{
    TEST(argc >= 1 && !argv[argc] && argv[0] == cwd() + "/ConsoleProbe.dll");
    TEST(windaot_android_console(1, nullptr, 0));
    TEST(!windaot_android_console(1, "x", static_cast<size_t>(INT_MAX) + 1));
    if (argc == 1) return 23;
    TEST(argc == 4 && std::string(argv[2]).empty() && std::string(argv[3]) == u8"空 格😀");
    std::string mode(argv[1]);
    if (mode == "success") {
        TEST(send(std::string("a\0b", 3) + u8"你好😀"));
        std::thread worker([] { TEST(detached() && send("background") && detached()); });
        worker.join();
    } else if (mode == "foreground") {
        TEST(!send("first") && !send("disabled"));
        throw 1; // An unwinding program must not replace the original Java failure.
    } else if (mode == "background") {
        std::thread worker([] { TEST(detached() && !send("first") && detached()); });
        worker.join();
        TEST(!send("disabled"));
    } else if (mode == "prior") {
        TEST(!send("first"));
        void* current = nullptr;
        TEST(vm->GetEnv(&current, JNI_VERSION_1_6) == JNI_OK);
        auto env = static_cast<JNIEnv*>(current);
        jclass type = env->FindClass("java/lang/IllegalStateException");
        TEST(type && env->ThrowNew(type, "already pending") == JNI_OK);
    } else if (mode == "overlap") {
        std::thread worker([] { TEST(!send("left")); });
        TEST(!send("right"));
        worker.join();
    } else if (mode == "drain") {
        outstanding = std::thread([] { TEST(!send("drain")); });
        std::unique_lock<std::mutex> lock(gate);
        TEST(started.wait_for(lock, std::chrono::seconds(5), [] { return inCallback; }));
        // Return while the Java callback is still in flight.
    } else if (mode == "native") {
        throw 2;
    } else {
        TEST(false);
    }
    return 23;
}
