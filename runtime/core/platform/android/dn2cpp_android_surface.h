#pragma once

#include <android/native_window_jni.h>
#include <atomic>
#include <climits>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <memory>
#include <mutex>
#include <utility>

namespace dn2cpp_android
{
// One owner per activity. SurfaceHolder supplies the physical dimensions and
// RGBA_8888 format. Never resize a producer to make a stale frame fit.
class Surface
{
    using Window = std::unique_ptr<ANativeWindow, decltype(&ANativeWindow_release)>;
    std::mutex changes_;
    std::mutex drawing_;
    std::atomic<int> active_{0};
    Window window_{nullptr, ANativeWindow_release};
    int generation_ = 0;
    int width_ = 0;
    int height_ = 0;

    int check(int generation) const
    {
        const int active = active_.load(std::memory_order_acquire);
        return active == generation ? 0 : (active ? -2 : -5);
    }

    static bool fits(const void* address, uint64_t bytes)
    {
        return address && bytes && bytes - 1 <= UINTPTR_MAX - reinterpret_cast<uintptr_t>(address);
    }

    int copy(const ANativeWindow_Buffer& buffer, const void* rgba, int stride) const
    {
        if (buffer.width != width_ || buffer.height != height_ ||
            buffer.format != WINDOW_FORMAT_RGBA_8888 || buffer.stride < width_ || buffer.stride > INT_MAX / 4)
            return -5;

        // ANativeWindow counts stride in pixels. The caller counts bytes.
        const size_t pitch = static_cast<size_t>(buffer.stride) * 4;
        const size_t row = static_cast<size_t>(width_) * 4;
        if (!fits(buffer.bits, static_cast<uint64_t>(height_ - 1) * pitch + row)) return -5;
        auto* dst = static_cast<unsigned char*>(buffer.bits);
        const auto* src = static_cast<const unsigned char*>(rgba);
        for (size_t y = 0; y < static_cast<size_t>(height_); ++y)
            std::memcpy(dst + y * pitch, src + y * stride, row);
        return 0;
    }

public:
    Surface() = default;
    Surface(const Surface&) = delete;
    Surface& operator=(const Surface&) = delete;
    ~Surface() { clear(); }

    int replace(JNIEnv* env, jobject javaSurface, int width, int height, int format)
    {
        std::lock_guard<std::mutex> change(changes_);
        active_.store(0, std::memory_order_release);
        std::lock_guard<std::mutex> draw(drawing_);
        window_.reset();
        if (!env || !javaSurface || width <= 0 || height <= 0 || width > INT_MAX / 4) return -1;
        if (format != WINDOW_FORMAT_RGBA_8888) return -5;
        if (generation_ == INT_MAX || env->ExceptionCheck()) return -4;

        // fromSurface already owns one reference. Keep it only on success.
        Window acquired(ANativeWindow_fromSurface(env, javaSurface), ANativeWindow_release);
        if (env->ExceptionCheck()) return -4;
        if (!acquired) return -5;
        window_ = std::move(acquired);
        width_ = width;
        height_ = height;
        active_.store(++generation_, std::memory_order_release);
        return generation_;
    }

    int clear()
    {
        std::lock_guard<std::mutex> change(changes_);
        // Close admission first. A blocked lock or post must finish before
        // returning to surfaceDestroyed and releasing the native reference.
        const int old = active_.exchange(0, std::memory_order_acq_rel);
        std::lock_guard<std::mutex> draw(drawing_);
        window_.reset();
        return old;
    }

    int present(int generation, void* rgba, int length, int width, int height, int stride)
    {
        if (generation <= 0 || length < 0 || (!rgba && length != 0) || width <= 0 || height <= 0 ||
            width > INT_MAX / 4 || stride < width * 4)
            return -1;
        const uint64_t required = static_cast<uint64_t>(height - 1) * stride + width * 4;
        if (required > static_cast<uint64_t>(length)) return -3;
        if (!fits(rgba, required)) return -1;

        if (int status = check(generation)) return status;
        std::unique_lock<std::mutex> draw(drawing_, std::try_to_lock);
        if (!draw) return -6;
        if (int status = check(generation)) return status;
        if (width != width_ || height != height_) return -5;

        ANativeWindow* window = window_.get();
        const int w = ANativeWindow_getWidth(window);
        const int h = ANativeWindow_getHeight(window);
        const int format = ANativeWindow_getFormat(window);
        if (w < 0 || h < 0 || format < 0) return -4;
        if (w != width || h != height || format != WINDOW_FORMAT_RGBA_8888) return -5;

        ANativeWindow_Buffer buffer{};
        if (ANativeWindow_lock(window, &buffer, nullptr) != 0) return -4;
        // A resize or retirement can race a blocking lock. Recheck before
        // writing and always pair a successful lock with exactly one post.
        int status = check(generation);
        if (status == 0) status = copy(buffer, rgba, stride);
        if (ANativeWindow_unlockAndPost(window) != 0) return -4;
        return status;
    }
};
} // namespace dn2cpp_android
