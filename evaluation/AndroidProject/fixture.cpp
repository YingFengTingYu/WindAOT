#include <jni.h>
#include <cstdio>
#include <string>

// Exercise the host's library name, entry point, callback and shared asset contract.
extern "C" JNIEXPORT jint JNICALL Java_org_windaot_host_MainActivity_nativeMain(
    JNIEnv* env, jclass host, jstring directory, jobjectArray args)
{
    if (!directory || !args || env->GetArrayLength(args) != 0) return 1;
    const char* root = env->GetStringUTFChars(directory, nullptr);
    if (!root) return 2;
    const std::string path = std::string(root) + "/content/message.txt";
    env->ReleaseStringUTFChars(directory, root);

    std::FILE* input = std::fopen(path.c_str(), "rb");
    if (!input) return 3;
    char message[64] = {};
    const bool read = std::fgets(message, sizeof(message), input) != nullptr;
    std::fclose(input);
    if (!read || std::string(message) != "Android fixture OK\n") return 4;

    const jmethodID output = env->GetStaticMethodID(host, "onOutput", "(Ljava/lang/String;)V");
    if (!output) return 5;
    jstring text = env->NewStringUTF(message);
    if (!text) return 6;
    env->CallStaticVoidMethod(host, output, text);
    env->DeleteLocalRef(text);
    return env->ExceptionCheck() ? 7 : 0;
}
