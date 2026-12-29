#pragma once

// Explicit VM lifetime. A JavaVM and global references may cross threads.
// Environments, local references and frames belong to the current thread.
#include <jni.h>
#include <cstdio>
#include <type_traits>
#include <utility>

namespace dn2cpp_android
{
inline JavaVM* java_vm(JNIEnv* env) noexcept
{
    JavaVM* vm = nullptr;
    return env && !env->ExceptionCheck() && env->GetJavaVM(&vm) == JNI_OK ? vm : nullptr;
}

enum class AttachMode { Normal, Daemon };

class ScopedEnv
{
    JavaVM* vm_;
    JNIEnv* env_ = nullptr;
    jint status_ = JNI_ERR;
    bool attached_ = false;

public:
    explicit ScopedEnv(JavaVM* vm, AttachMode mode = AttachMode::Normal) noexcept : vm_(vm)
    {
        if (!vm) return;
        void* current = nullptr;
        status_ = vm->GetEnv(&current, JNI_VERSION_1_6);
        if (status_ == JNI_OK)
            env_ = static_cast<JNIEnv*>(current);
        else if (status_ == JNI_EDETACHED)
        {
            // The C++ wrappers in the NDK and desktop JDK use different types.
#ifdef __ANDROID__
            JNIEnv* thread = nullptr;
#else
            void* thread = nullptr;
#endif
            status_ = mode == AttachMode::Daemon ? vm->AttachCurrentThreadAsDaemon(&thread, nullptr)
                                                 : vm->AttachCurrentThread(&thread, nullptr);
            if (status_ == JNI_OK)
            {
                env_ = static_cast<JNIEnv*>(thread);
                attached_ = true;
            }
        }
    }

    ScopedEnv(const ScopedEnv&) = delete;
    ScopedEnv& operator=(const ScopedEnv&) = delete;
    ~ScopedEnv()
    {
        if (!attached_) return;
        // No Java caller on this thread. The owner must report or transfer
        // exceptions before leaving this scope. Never describe/clear them here.
        if (pending())
            std::fputs("WindAOT JNI: native worker detaching with a pending Java exception\n", stderr);
        if (vm_->DetachCurrentThread() != JNI_OK)
            std::fputs("WindAOT JNI: DetachCurrentThread failed\n", stderr);
    }

    JNIEnv* get() const noexcept { return env_; }
    jint status() const noexcept { return status_; }
    bool attached_here() const noexcept { return attached_; }
    bool pending() const noexcept { return env_ && env_->ExceptionCheck(); }
    explicit operator bool() const noexcept { return env_ != nullptr; }
};

template<class T = jobject>
class LocalRef
{
    JNIEnv* env_ = nullptr;
    T ref_ = nullptr;
    friend class LocalFrame;

public:
    LocalRef() noexcept = default;
    // Adopt an owned local. For a borrowed parameter use copy() instead.
    LocalRef(JNIEnv* env, T owned) noexcept : env_(env), ref_(owned) {}
    static LocalRef copy(JNIEnv* env, T borrowed) noexcept
    {
        return LocalRef(env, env && borrowed && !env->ExceptionCheck()
            ? static_cast<T>(env->NewLocalRef(borrowed)) : nullptr);
    }

    LocalRef(const LocalRef&) = delete;
    LocalRef& operator=(const LocalRef&) = delete;
    LocalRef(LocalRef&& other) noexcept : env_(other.env_), ref_(other.release()) {}
    LocalRef& operator=(LocalRef&& other) noexcept
    {
        if (this != &other)
        {
            reset();
            env_ = other.env_;
            ref_ = other.release();
        }
        return *this;
    }
    ~LocalRef() { reset(); }

    T get() const noexcept { return ref_; }
    explicit operator bool() const noexcept { return ref_ != nullptr; }
    T release() noexcept
    {
        T r = ref_;
        ref_ = nullptr;
        return r;
    }
    void reset() noexcept
    {
        if (ref_) env_->DeleteLocalRef(release());
    }
};

class LocalFrame
{
    JNIEnv* env_ = nullptr;

public:
    explicit LocalFrame(JNIEnv* env, jint capacity = 16) noexcept
    {
        if (env && capacity > 0 && !env->ExceptionCheck() && env->PushLocalFrame(capacity) == JNI_OK)
            env_ = env;
    }
    LocalFrame(const LocalFrame&) = delete;
    LocalFrame& operator=(const LocalFrame&) = delete;
    ~LocalFrame() { if (env_) env_->PopLocalFrame(nullptr); }
    explicit operator bool() const noexcept { return env_ != nullptr; }

    // All other LocalRef owners from this frame must have left scope first.
    template<class T>
    LocalRef<T> pop(LocalRef<T>&& keep) noexcept
    {
        JNIEnv* env = env_;
        if (!env || (keep && keep.env_ != env)) return {};
        env_ = nullptr;
        T r = keep.release();
        return LocalRef<T>(env, static_cast<T>(env->PopLocalFrame(env->ExceptionCheck() ? nullptr : r)));
    }
};

namespace detail
{
template<class T, bool Weak>
class GlobalOwner
{
    JavaVM* vm_ = nullptr;
    jobject ref_ = nullptr;

    void dispose() noexcept
    {
        if (!reset())
            std::fputs("WindAOT JNI: cannot attach to release a global reference\n", stderr);
    }

protected:
    jobject handle() const noexcept { return ref_; }
    LocalRef<T> local(JNIEnv* env) const noexcept
    {
        if (!ref_ || java_vm(env) != vm_) return {};
        // Do not test a weak reference and use it later. Acquire a strong
        // local in one operation, returning null if it has been collected.
        return LocalRef<T>(env, static_cast<T>(env->NewLocalRef(ref_)));
    }

public:
    GlobalOwner() noexcept = default;
    GlobalOwner(JNIEnv* env, T borrowed) noexcept : vm_(borrowed ? java_vm(env) : nullptr)
    {
        if (vm_) ref_ = Weak ? env->NewWeakGlobalRef(borrowed) : env->NewGlobalRef(borrowed);
    }
    GlobalOwner(const GlobalOwner&) = delete;
    GlobalOwner& operator=(const GlobalOwner&) = delete;
    GlobalOwner(GlobalOwner&& other) noexcept : vm_(other.vm_), ref_(other.release()) {}
    GlobalOwner& operator=(GlobalOwner&& other) noexcept
    {
        if (this != &other)
        {
            std::swap(vm_, other.vm_);
            std::swap(ref_, other.ref_);
            // If attachment fails the source still owns the old handle.
            other.reset();
        }
        return *this;
    }
    ~GlobalOwner() { dispose(); }

    // For a weak reference this only says the handle exists.
    explicit operator bool() const noexcept { return ref_ != nullptr; }
    using Handle = typename std::conditional<Weak, jweak, T>::type;
    Handle release() noexcept
    {
        Handle r = static_cast<Handle>(ref_);
        ref_ = nullptr;
        return r;
    }
    // An explicit reset can be retried on attach failure. All global
    // references must be released before their VM shuts down.
    bool reset() noexcept
    {
        if (!ref_) return true;
        ScopedEnv scope(vm_, AttachMode::Daemon);
        if (!scope) return false;
        if (Weak) scope.get()->DeleteWeakGlobalRef(release());
        else scope.get()->DeleteGlobalRef(release());
        return true;
    }
};
} // namespace detail

template<class T = jobject>
class GlobalRef : public detail::GlobalOwner<T, false>
{
public:
    using detail::GlobalOwner<T, false>::GlobalOwner;
    T get() const noexcept { return static_cast<T>(this->handle()); }
};

template<class T = jobject>
class WeakGlobalRef : public detail::GlobalOwner<T, true>
{
public:
    using detail::GlobalOwner<T, true>::GlobalOwner;
    LocalRef<T> lock(JNIEnv* env) const noexcept { return this->local(env); }
};
} // namespace dn2cpp_android
