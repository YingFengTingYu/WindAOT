// Window host ABI v1. Android callbacks run on the UI thread. The managed
// program polls copied data and never holds a Java or ANativeWindow pointer.
#include "platform/android/dn2cpp_android_jni.h"
#include "platform/android/dn2cpp_android_surface.h"
#include <algorithm>
#include <chrono>
#include <climits>
#include <condition_variable>
#include <cstdint>
#include <cstring>
#include <deque>
#include <map>
#include <memory>
#include <mutex>
#include <utility>
#include <vector>

extern "C" void windaot_android_callback_error(JNIEnv*);

using namespace dn2cpp_android;

namespace {
static_assert(sizeof(jchar) == 2 && sizeof(jint) == 4, "Window ABI needs UTF-16 and Int32");

enum Kind {
    Created = 1, Resumed = 3, Paused = 4, Stopped = 5, Destroyed = 6,
    SurfaceAvailable = 8, SurfaceLost = 9, Touch = 10, EditorAction = 13,
    CommandResult = 15, Overflow = 16
};
enum Command { ShowIme = 1, HideIme = 2, CheckPermission = 3, RequestPermission = 4, Finish = 5 };
enum Status { Invalid = -1, Stale = -2, Short = -3, Failure = -4, Unavailable = -5, Busy = -6 };
const int maxText = 16384;

void fail(JNIEnv* env, const char* reason)
{
    if (env->ExceptionCheck()) return;
    LocalRef<jclass> error(env, env->FindClass("java/lang/IllegalStateException"));
    if (error) env->ThrowNew(error.get(), reason);
}

struct Event {
    int32_t words[8];
    std::vector<jchar> text;

    Event(int kind, int token, int generation, int a = 0, int b = 0, int c = 0, int d = 0)
        : words{kind, token, generation, a, b, c, d, 0} {}
    bool move() const { return words[0] == Touch && words[3] == 2; }

    enum Retention { Motion, Input, Transition };
    Retention retention() const
    {
        if (move()) return Motion;
        return words[0] >= Touch && words[0] <= EditorAction ? Input : Transition;
    }

    bool read(JNIEnv* env, jstring value)
    {
        if (!value) return true;
        jsize length = env->GetStringLength(value);
        if (env->ExceptionCheck()) return false;
        if (length > maxText) {
            fail(env, "Android window text exceeds the UTF-16 limit");
            return false;
        }
        text.resize(static_cast<size_t>(length));
        if (length) env->GetStringRegion(value, 0, length, text.data());
        words[7] = length;
        return !env->ExceptionCheck();
    }
};

// The gate protects peer membership, lifecycle state and the queue. Never
// hold it over a Java call, attachment, native window lock or release.
std::mutex gate;
std::condition_variable ready;

class Events {
    std::deque<Event> queue_;
    int dropped_ = 0;
    // A short read or overflow reserves the head for the single consumer.
    bool reserved_ = false;

public:
    void put(Event event)
    {
        if (event.move() && queue_.size() > (reserved_ ? 1u : 0u)) {
            Event& last = queue_.back();
            if (last.move() && last.words[1] == event.words[1] && last.words[2] == event.words[2] &&
                last.words[4] == event.words[4]) {
                last = std::move(event);
                return;
            }
        }
        // At most 256 independently bounded snapshots. Preserve transitions
        // where possible, but report any loss even if the UI outruns Main.
        if (queue_.size() == 256) {
            auto first = queue_.begin() + (reserved_ ? 1 : 0);
            // Drop the oldest event at the lowest priority, including the
            // incoming event if it alone has that priority.
            auto victim = std::min_element(first, queue_.end(), [](const Event& a, const Event& b) {
                return a.retention() < b.retention();
            });
            if (dropped_ < INT_MAX) ++dropped_;
            if (event.retention() < victim->retention()) return;
            queue_.erase(victim);
        }
        queue_.push_back(std::move(event));
        ready.notify_one();
    }

    int poll(void* words, void* buffer, int capacity, int timeout)
    {
        std::unique_lock<std::mutex> lock(gate);
        auto available = [this] { return dropped_ != 0 || !queue_.empty(); };
        if (timeout < 0) ready.wait(lock, available);
        else if (!available() && (timeout == 0 ||
            !ready.wait_for(lock, std::chrono::milliseconds(timeout), available))) return 0;
        if (dropped_ && !reserved_) {
            Event overflow(Overflow, 0, 0, dropped_);
            std::memcpy(words, overflow.words, sizeof(overflow.words));
            dropped_ = 0;
            // More arrivals before the next poll must not starve delivery.
            reserved_ = true;
            return 1;
        }
        const Event& item = queue_.front();
        std::memcpy(words, item.words, sizeof(item.words));
        if (capacity < item.words[7]) {
            reserved_ = true;
            return Short;
        }
        if (!item.text.empty()) std::memcpy(buffer, item.text.data(), item.text.size() * sizeof(jchar));
        reserved_ = false;
        queue_.pop_front();
        return 1;
    }
};
Events events;

struct Peer {
    JavaVM* const vm;
    WeakGlobalRef<> owner;
    jmethodID const enqueue;
    Surface surface;
    bool resumed = false;
    int generation = 0;

    Peer(JNIEnv* env, jobject activity, jmethodID post)
        : vm(java_vm(env)), owner(env, activity), enqueue(post) {}
};

int nextToken = 0;
std::map<int, std::shared_ptr<Peer>> peers;

std::shared_ptr<Peer> lookup(int token)
{
    std::lock_guard<std::mutex> lock(gate);
    auto found = peers.find(token);
    return found == peers.end() ? nullptr : found->second;
}

// Ignore late callbacks for a retired token. A different live Java object
// cannot publish to or destroy another Activity's queue.
std::shared_ptr<Peer> checked(JNIEnv* env, jobject owner, int token)
{
    auto peer = lookup(token);
    if (!peer) return {};
    auto local = peer->owner.lock(env);
    if (!local || !env->IsSameObject(owner, local.get())) {
        fail(env, "Android window token belongs to a different Activity");
        return {};
    }
    return peer;
}

void retireSurface(int token, Peer& peer)
{
    int old = peer.surface.clear();
    if (!old) return;
    std::lock_guard<std::mutex> lock(gate);
    peer.generation = 0;
    events.put(Event(SurfaceLost, token, old));
}
} // namespace

extern "C" JNIEXPORT jint JNICALL Java_org_windaot_host_WindowActivity_attachWindow(
    JNIEnv* env, jobject owner, jboolean restored)
{
    if (env->ExceptionCheck()) return 0;
    try {
        LocalRef<jclass> type(env, env->GetObjectClass(owner));
        if (!type) return 0;
        jmethodID enqueue = env->GetMethodID(type.get(), "enqueue", "(IILjava/lang/String;)Z");
        if (!enqueue) return 0;
        auto peer = std::make_shared<Peer>(env, owner, enqueue);
        if (!peer->vm || !peer->owner) {
            fail(env, "Cannot retain Android window peer");
            return 0;
        }
        std::lock_guard<std::mutex> lock(gate);
        if (nextToken == INT_MAX) return 0;
        int token = ++nextToken;
        peers.emplace(token, peer);
        try {
            events.put(Event(Created, token, 0, restored == JNI_TRUE ? 1 : 0));
        } catch (...) {
            peers.erase(token);
            throw;
        }
        return token;
    } catch (...) {
        fail(env, "Cannot attach Android window");
        return 0;
    }
}

extern "C" JNIEXPORT void JNICALL Java_org_windaot_host_WindowActivity_publish(
    JNIEnv* env, jobject owner, jint token, jint kind, jint a, jint b, jint c, jint d, jstring text)
{
    if (env->ExceptionCheck()) return;
    try {
        auto peer = checked(env, owner, token);
        if (!peer) return;
        if (kind <= Created || kind > CommandResult || kind == SurfaceAvailable || kind == SurfaceLost) {
            fail(env, "Invalid Android window event");
            return;
        }
        Event event(kind, token, 0, a, b, c, d);
        if (!event.read(env, text)) return;
        if (kind == Destroyed) retireSurface(token, *peer);
        std::lock_guard<std::mutex> lock(gate);
        if (kind == Resumed) peer->resumed = true;
        if (kind == Paused || kind == Stopped || kind == Destroyed) peer->resumed = false;
        if (kind == Destroyed) peers.erase(token);
        event.words[2] = peer->generation;
        events.put(std::move(event));
    } catch (...) {
        fail(env, "Cannot publish Android window event");
    }
}

extern "C" JNIEXPORT void JNICALL Java_org_windaot_host_WindowActivity_surface(
    JNIEnv* env, jobject owner, jint token, jobject surface, jint width, jint height, jint format)
{
    if (env->ExceptionCheck()) return;
    try {
        auto peer = checked(env, owner, token);
        if (!peer) return;
        retireSurface(token, *peer);
        if (!surface) return;
        int generation = peer->surface.replace(env, surface, width, height, format);
        if (generation <= 0) {
            fail(env, "Cannot acquire Android RGBA_8888 surface");
            return;
        }
        std::lock_guard<std::mutex> lock(gate);
        peer->generation = generation;
        events.put(Event(SurfaceAvailable, token, generation, width, height, format));
    } catch (...) {
        fail(env, "Cannot update Android window surface");
    }
}

extern "C" int32_t windaot_android_poll_event(
    void* words, int32_t wordCount, void* text, int32_t capacity, int32_t timeout)
{
    if (!words || wordCount < 8 || capacity < 0 || (!text && capacity) || timeout < -1 || timeout > 60000)
        return Invalid;
    try {
        return events.poll(words, text, capacity, timeout);
    } catch (...) {
        return Failure;
    }
}

extern "C" int32_t windaot_android_command(
    int32_t token, int32_t command, int32_t request, void* text, int32_t length)
{
    if (token <= 0 || request <= 0 || command < ShowIme || command > Finish ||
        length < 0 || length > maxText || (!text && length) ||
        ((command == HideIme || command == Finish) && length) ||
        ((command == CheckPermission || command == RequestPermission) && !length))
        return Invalid;
    try {
        auto peer = lookup(token);
        if (!peer) return Stale;
        ScopedEnv scope(peer->vm, AttachMode::Daemon);
        if (!scope || scope.pending()) return Failure;
        JNIEnv* env = scope.get();
        auto owner = peer->owner.lock(env);
        if (scope.pending()) {
            windaot_android_callback_error(env);
            return Failure;
        }
        if (!owner) {
            // A collected weak owner has no future UI callbacks.
            std::lock_guard<std::mutex> lock(gate);
            peers.erase(token);
            return Stale;
        }
        LocalRef<jstring> value;
        if (length) {
            std::vector<jchar> chars(static_cast<size_t>(length));
            std::memcpy(chars.data(), text, chars.size() * sizeof(jchar));
            value = LocalRef<jstring>(env, env->NewString(chars.data(), length));
            if (!value) {
                if (scope.pending()) windaot_android_callback_error(env);
                return Failure;
            }
        }
        // The UI may retire the token while this work is queued. Destroyed
        // terminates any outstanding requests; Java checks it again on delivery.
        jboolean accepted = env->CallBooleanMethod(owner.get(), peer->enqueue, command, request, value.get());
        if (scope.pending()) {
            windaot_android_callback_error(env);
            return Failure;
        }
        return accepted == JNI_TRUE ? 0 : Failure;
    } catch (...) {
        return Failure;
    }
}

extern "C" int32_t windaot_android_present_rgba(int32_t token, int32_t generation,
    void* rgba, int32_t length, int32_t width, int32_t height, int32_t stride)
{
    if (token <= 0 || generation <= 0) return Invalid;
    try {
        auto peer = lookup(token);
        if (!peer) return Stale;
        {
            std::lock_guard<std::mutex> lock(gate);
            if (!peer->generation) return Unavailable;
            if (generation != peer->generation) return Stale;
            if (!peer->resumed) return Busy;
        }
        return peer->surface.present(generation, rgba, length, width, height, stride);
    } catch (...) {
        return Failure;
    }
}
