// The actual bundled collector, exercised from a manually registered C++ thread.
#include "dn2cpp_atomic_word.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <sched.h>
#include <signal.h>
#include <thread>
#define GC_NO_THREAD_REDIRECTS 1
#include "gc.h"

#define CHECK(test) do { if (!(test)) { \
    std::fprintf(stderr, "GC check failed at %d\n", __LINE__); std::abort(); \
} } while (false)

namespace {
struct Node { int id; unsigned char* data; };
using Root = Dn2CppAtomicWord<Node*>;
static_assert(Dn2CppWordLockFree<Node*>::value && sizeof(Root) == sizeof(Node*), "GC pointer slot");
static_assert(Dn2CppWordLockFree<unsigned>::value, "GC counters require lock-free words");
Dn2CppAtomicWord<unsigned> finalized[3];
Root* root;
void** weak;
Dn2CppAtomicWord<unsigned> phase{0};

void GC_CALLBACK finish(void* object, void*) {
    Node* n = static_cast<Node*>(object);
    CHECK(n->id >= 0 && n->id < 3 && n->data && *n->data == 42 + n->id);
    finalized[n->id].fetch_add(1, std::memory_order_relaxed);
}

Node* make(int id) {
    Node* n = static_cast<Node*>(GC_malloc(sizeof(Node)));
    CHECK(n);
    n->id = id;
    n->data = static_cast<unsigned char*>(GC_malloc_atomic(1));
    CHECK(n->data);
    *n->data = static_cast<unsigned char>(42 + id);
    GC_end_stubborn_change(n);
    GC_register_finalizer_no_order(n, finish, nullptr, nullptr, nullptr);
    return n;
}

void worker() {
    GC_stack_base stack = {};
    CHECK(GC_get_stack_base(&stack) == GC_SUCCESS && stack.mem_base);
    CHECK(GC_register_my_thread(&stack) == GC_SUCCESS && GC_thread_is_registered());
    const auto bytes = GC_get_thread_requested_bytes();
    Node* volatile local = make(1);
    root->store(make(2), std::memory_order_release);
    *weak = make(0);
    CHECK(GC_general_register_disappearing_link(weak, *weak) == GC_SUCCESS);
    for (int i = 1; i < 48; ++i) make(0);
    CHECK(GC_get_thread_requested_bytes() > bytes);
    phase.store(1, std::memory_order_release);
    while (phase.load(std::memory_order_acquire) == 1) sched_yield();
    CHECK(*local->data == 43 && *root->load(std::memory_order_acquire)->data == 44);
    local = nullptr;
    CHECK(GC_unregister_my_thread() == GC_SUCCESS && !GC_thread_is_registered());
}

void collect() {
    GC_gcollect();
    while (GC_invoke_finalizers() != 0) {}
}
} // namespace

extern "C" __attribute__((visibility("default"))) int historical_gc_probe(bool incremental) {
    GC_set_no_dls(1);
    GC_set_finalize_on_demand(1);
#if defined(__arm__) && __ANDROID_API__ < 21
    // Paired with NO_SIGNALS_UNBLOCK_IN_MAIN. Old Bionic pthread_sigmask
    // passes a four-byte mask to rt_sigprocmask, which rejects that size.
    sigset_t mask;
    CHECK(!sigemptyset(&mask) && !sigaddset(&mask, GC_get_suspend_signal()));
    CHECK(!sigaddset(&mask, GC_get_thr_restart_signal()));
    CHECK(!sigprocmask(SIG_UNBLOCK, &mask, nullptr));
#endif
    GC_INIT();
    GC_set_java_finalization(1);
    GC_allow_register_threads();
    if (incremental) GC_enable_incremental();
    CHECK(!!GC_is_incremental_mode() == incremental && GC_thread_is_registered());

    root = new Root(nullptr);
    weak = static_cast<void**>(GC_malloc_atomic(sizeof(void*)));
    CHECK(root && weak);
    GC_add_roots(root, root + 1);
    GC_add_roots(&weak, &weak + 1);
    std::thread thread(worker);
    while (!phase.load(std::memory_order_acquire)) sched_yield();
    const GC_word before = GC_get_gc_no();
    if (incremental) {
        GC_start_incremental_collection();
        while (GC_collect_a_little()) {}
        CHECK(GC_get_gc_no() > before);
    }
    collect();
    CHECK(GC_get_gc_no() > before && !finalized[1] && !finalized[2]);
    CHECK(phase.fetch_or(2) == 1);
    thread.join();
    CHECK(phase.exchange(0) == 3);
    for (int i = 0; i < 4; ++i) collect();
    CHECK(!*weak && finalized[0] == 48 && finalized[1] == 1 && !finalized[2]);
    // Leave the pointer in the slot. Only registration should keep it alive.
    GC_remove_roots(root, root + 1);
    for (int i = 0; i < 4; ++i) collect();
    CHECK(finalized[2] == 1);
    GC_remove_roots(&weak, &weak + 1);
    GC_free(weak);
    delete root;
    std::printf("PASS gc %s ptr=%zu thread tls weak roots finalized=48+1+1\n",
                incremental ? "incremental" : "full", sizeof(void*));
    return 0;
}

int main(int argc, char** argv) {
    if (argc == 1) return historical_gc_probe(false);
    if (argc == 2 && std::strcmp(argv[1], "--incremental") == 0) return historical_gc_probe(true);
    return 1;
}
