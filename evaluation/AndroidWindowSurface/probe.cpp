#include "platform/android/dn2cpp_android_surface.h"

#ifdef __ANDROID__
// Exercise all entry points against libandroid at link time.
extern "C" __attribute__((visibility("default"))) int surface_probe(
    JNIEnv* env, jobject surface, int width, int height, int format, void* data, int length, int stride)
{
    dn2cpp_android::Surface owner;
    const int generation = owner.replace(env, surface, width, height, format);
    if (generation < 0) return generation;
    const int status = owner.present(generation, data, length, width, height, stride);
    return owner.clear() == generation ? status : -4;
}
#else
#include <array>
#include <chrono>
#include <condition_variable>
#include <cstdio>
#include <cstdlib>
#include <thread>
#include <type_traits>

using dn2cpp_android::Surface;
using namespace std::chrono;
static_assert(!std::is_copy_constructible<Surface>::value, "unique window owner");

static void check(bool ok, int line)
{
    if (ok) return;
    std::fprintf(stderr, "surface check failed on line %d\n", line);
    std::abort();
}
#define TEST(x) check((x), __LINE__)

enum class Pause { None, Lock, Post };

struct ANativeWindow
{
    std::array<unsigned char, 46> pixels;
    ANativeWindow_Buffer buffer{3, 2, 5, WINDOW_FORMAT_RGBA_8888, pixels.data() + 3};
    int width = 3, height = 2, format = WINDOW_FORMAT_RGBA_8888;
    int locks = 0, posts = 0, lockError = 0, postError = 0;
    std::atomic<int> refs{0};
    bool unavailable = false, locked = false;
    std::mutex gate;
    std::condition_variable changed;
    Pause pause = Pause::None;
    bool waiting = false;

    ANativeWindow() { pixels.fill(0xCC); }
    ~ANativeWindow() { TEST(!locked && refs == 0); }

    void block(Pause step)
    {
        std::unique_lock<std::mutex> lock(gate);
        if (pause != step) return;
        waiting = true;
        changed.notify_one();
        TEST(changed.wait_for(lock, seconds(8), [this] { return !waiting; }));
    }
};

ANativeWindow* ANativeWindow_fromSurface(JNIEnv* env, jobject surface)
{
    TEST(env && !env->pending && surface);
    if (surface->unavailable) return nullptr;
    ++surface->refs;
    env->pending = env->raiseOnAcquire;
    return surface;
}

void ANativeWindow_release(ANativeWindow* w)
{
    TEST(!w->locked && --w->refs == 0);
}
int ANativeWindow_getWidth(ANativeWindow* w) { return w->width; }
int ANativeWindow_getHeight(ANativeWindow* w) { return w->height; }
int ANativeWindow_getFormat(ANativeWindow* w) { return w->format; }
int ANativeWindow_lock(ANativeWindow* w, ANativeWindow_Buffer* buffer, ARect* dirty)
{
    TEST(w->refs == 1 && !w->locked && !dirty);
    ++w->locks;
    if (w->lockError) return w->lockError;
    w->locked = true;
    w->block(Pause::Lock);
    *buffer = w->buffer;
    return 0;
}
int ANativeWindow_unlockAndPost(ANativeWindow* w)
{
    TEST(w->refs == 1 && w->locked);
    ++w->posts;
    w->block(Pause::Post);
    w->locked = false;
    return w->postError;
}

// Two 12-byte rows, a 3-byte gap and no padding after the last row.
static unsigned char input[27];
static int draw(Surface& surface, int generation)
{
    return surface.present(generation, input, sizeof(input), 3, 2, 15);
}

static void lifetime()
{
    JNIEnv env;
    ANativeWindow w;
    Surface surface;
    TEST(surface.clear() == 0 && draw(surface, 1) == -5);
    TEST(surface.replace(nullptr, &w, 3, 2, 1) == -1);
    TEST(surface.replace(&env, nullptr, 3, 2, 1) == -1);
    TEST(surface.replace(&env, &w, 0, 2, 1) == -1);
    TEST(surface.replace(&env, &w, 3, 2, 4) == -5);
    w.unavailable = true;
    TEST(surface.replace(&env, &w, 3, 2, 1) == -5);
    w.unavailable = false;
    env.raiseOnAcquire = true;
    TEST(surface.replace(&env, &w, 3, 2, 1) == -4 && env.pending && w.refs == 0);
    TEST(surface.replace(&env, &w, 3, 2, 1) == -4 && env.pending);
    env.pending = env.raiseOnAcquire = false;
    const int first = surface.replace(&env, &w, 3, 2, 1);
    const int second = surface.replace(&env, &w, 3, 2, 1);
    TEST(first > 0 && second > first && w.refs == 1 && draw(surface, first) == -2);
    TEST(surface.clear() == second && surface.clear() == 0 && w.refs == 0);
    TEST(surface.replace(&env, &w, 3, 2, 1) > second);
    TEST(surface.replace(&env, &w, 3, 2, 2) == -5 && !w.refs);
    TEST(surface.replace(&env, &w, 3, 2, 1) > second); // destructor releases it
}

static void frames()
{
    JNIEnv env;
    ANativeWindow w;
    Surface surface;
    const int gen = surface.replace(&env, &w, 3, 2, 1);
    TEST(draw(surface, 0) == -1);
    TEST(surface.present(gen, nullptr, 27, 3, 2, 15) == -1);
    TEST(surface.present(gen, nullptr, 0, 3, 2, 15) == -3);
    TEST(surface.present(gen, input, -1, 3, 2, 15) == -1);
    TEST(surface.present(gen, input, 27, 3, 2, 11) == -1);
    TEST(surface.present(gen, input, 26, 3, 2, 15) == -3);
    TEST(surface.present(gen, input, INT_MAX, INT_MAX, 2, INT_MAX) == -1);
    TEST(surface.present(gen, input, INT_MAX, 3, INT_MAX, INT_MAX) == -3);
    TEST(surface.present(gen, input, 27, 2, 2, 15) == -5);
    w.width = 4;
    TEST(draw(surface, gen) == -5);
    w.width = -1;
    TEST(draw(surface, gen) == -4 && !w.locks);
    w.width = 3;
    w.lockError = -1;
    TEST(draw(surface, gen) == -4 && !w.posts);
    w.lockError = 0;
    const auto good = w.buffer;
    const auto empty = w.pixels;
    for (int fault = 0; fault < 6; ++fault) {
        w.buffer = good;
        switch (fault) {
            case 0: w.buffer.width = 4; break;
            case 1: w.buffer.height = 1; break;
            case 2: w.buffer.format = 2; break;
            case 3: w.buffer.stride = 1; break;
            case 4: w.buffer.stride = INT_MAX; break;
            case 5: w.buffer.bits = nullptr; break;
        }
        TEST(draw(surface, gen) == -5 && !w.locked && w.posts == fault + 1 && w.pixels == empty);
    }
    w.buffer = good;
    auto expected = empty;
    std::memcpy(expected.data() + 3, input, 12);
    std::memcpy(expected.data() + 23, input + 15, 12);
    TEST(draw(surface, gen) == 0 && w.pixels == expected && w.posts == 7);
    w.postError = -1;
    TEST(draw(surface, gen) == -4 && w.posts == 8 && !w.locked);
}

static void retire(Pause pause, bool replace)
{
    JNIEnv env;
    ANativeWindow first, second;
    Surface surface;
    first.pause = pause;
    const auto empty = first.pixels;
    const int gen = surface.replace(&env, &first, 3, 2, 1);
    int result = 0, retired = 0;
    std::thread writer([&] { result = draw(surface, gen); });
    {
        std::unique_lock<std::mutex> lock(first.gate);
        TEST(first.changed.wait_for(lock, seconds(4), [&] { return first.waiting; }));
    }
    TEST(draw(surface, gen) == -6);
    std::atomic<bool> finished{false};
    std::thread ui([&] {
        JNIEnv current;
        retired = replace ? surface.replace(&current, &second, 3, 2, 1) : surface.clear();
        finished = true;
    });
    // Observe closed admission while the writer remains inside lock or post.
    const auto deadline = steady_clock::now() + seconds(4);
    int status;
    do {
        status = draw(surface, gen);
        if (status != -6) break;
        std::this_thread::yield();
    } while (steady_clock::now() < deadline);
    TEST(status == -5 && !finished && first.refs == 1 && second.refs == 0);
    {
        std::lock_guard<std::mutex> lock(first.gate);
        first.waiting = false;
        first.changed.notify_one();
    }
    writer.join();
    ui.join();
    TEST(!first.refs && first.locks == 1 && first.posts == 1);
    if (pause == Pause::Lock) TEST(result == -5 && first.pixels == empty);
    else TEST(result == 0 && first.pixels != empty);
    if (replace) {
        TEST(retired > gen && draw(surface, gen) == -2 && draw(surface, retired) == 0);
    } else {
        TEST(retired == gen && surface.clear() == 0);
    }
}

int main()
{
    for (size_t i = 0; i < sizeof(input); ++i) input[i] = static_cast<unsigned char>(i + 1);
    lifetime();
    frames();
    for (Pause phase : {Pause::Lock, Pause::Post}) {
        retire(phase, false);
        retire(phase, true);
    }
    std::puts("PASS surface refs generation stride invalid lock post drain replace");
}
#endif
