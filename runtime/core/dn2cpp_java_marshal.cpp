// Android JavaMarshal for the nonmoving WindAOT heap. The SDK owns every
// context and all JNI references. The collector never looks inside either.
#include "dn2cpp_java_marshal.h"

#ifdef DN2CPP_JAVA_MARSHAL
#if !defined(DN2CPP_USE_BOEHM_GC) || !defined(GC_THREADS)
#error JavaMarshal requires the threaded Boehm collector
#endif

#include <gc.h>
#include <gc_inline.h>
#include <gc_mark.h>
#include <algorithm>
#include <cerrno>
#include <condition_variable>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <new>
#include <semaphore.h>
#include <sys/mman.h>
#include <thread>
#include <vector>

namespace
{
// System.Runtime.InteropServices.Java.{StronglyConnectedComponent,
// ComponentCrossReference,MarkCrossReferencesArgs}, in target pointer units.
struct Component { uintptr_t count; void** contexts; };
struct Edge { uintptr_t source, destination; };
struct Arguments
{
    uintptr_t count;
    Component* components;
    uintptr_t edgeCount;
    Edge* edges;
};
static_assert(sizeof(Arguments) == 4 * sizeof(void*) && sizeof(Component) == sizeof(Edge)
              && sizeof(Edge) == 2 * sizeof(void*), "JavaMarshal ABI");
static_assert(sizeof(Dn2CppGCHandle) == sizeof(void*), "GCHandle ABI");
using Callback = void (*)(Arguments*);

// All registry and batch transitions run under the collector allocation lock.
// A tracking token is a pooled cell whose target field stays null. Keeping this
// list outside the managed heap prevents even an opaque context from acting as
// a root. Only the collector and locked handle reads reveal target pointers.
struct Peer
{
    Peer* next;
    intptr_t token;
    void* context;
    GC_hidden_pointer hidden;
    bool candidate;
    bool released;

    void* target() const { return GC_REVEAL_POINTER(hidden); }
};
Peer* peers;

// WeakReference slots can themselves be collectible. Holding an address list
// of those slots would keep them alive or risk writing to reused storage.
// Remember a bridge clear until Boehm clears the corresponding long link.
// At that point *all* original short and long links have expired. New weak
// references created after resurrection have a newer generation.
struct Cleared
{
    Cleared* next;
    GC_hidden_pointer hidden;
    uint64_t generation;
};
Cleared* cleared;
uint64_t generation;

template<class F> void locked(F f)
{
    GC_call_with_alloc_lock([](void* p) -> void* { (*static_cast<F*>(p))(); return nullptr; }, &f);
}

Peer** find_peer(intptr_t token)
{
    Peer** p = &peers;
    while (*p && (*p)->token != token) p = &(*p)->next;
    return p;
}

void prune_cleared()
{
    Cleared* expired = nullptr;
    locked([&] {
        for (Cleared** p = &cleared; *p;)
        {
            Cleared* item = *p;
            if (item->hidden) { p = &item->next; continue; }
            *p = item->next;
            item->next = expired;
            expired = item;
        }
    });
    while (expired)
    {
        Cleared* item = expired;
        expired = item->next;
        GC_FREE(item);
    }
}

// A suspended mutator may own malloc, a C++ library lock or a runtime mutex.
// Build just the marked closure and its adjacency lists here. mmap supplies
// zeroed pages without calling a user-space allocator, including on API 24.
struct Node;
struct Link { Node* to; Link* next; };
struct Node
{
    Node* bucketNext;
    Node* next;
    void* object;
    Link* out;
    size_t index;
};
struct Root { Root* next; Node* node; void* context; };
struct Snapshot
{
    struct Block { Block* next; size_t size, used; };
    Block* blocks;
    Node** buckets;
    size_t capacity, count;
    Node* first;
    Node* last;
    Root* roots;

    template<class T> T* take(size_t n = 1)
    {
        static_assert(sizeof(T) % sizeof(void*) == 0, "unaligned snapshot record");
        if (n > (SIZE_MAX - sizeof(Block)) / sizeof(T)) std::abort();
        const size_t bytes = n * sizeof(T);
        if (!blocks || bytes > blocks->size - blocks->used)
        {
            size_t size = std::max<size_t>(65536, bytes + sizeof(Block));
            void* page = mmap(nullptr, size, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
            // Losing any part of the closure could expose reclaimed peers.
            if (page == MAP_FAILED) std::abort();
            blocks = new (page) Block{blocks, size, sizeof(Block)};
        }
        void* p = reinterpret_cast<char*>(blocks) + blocks->used;
        blocks->used += bytes;
        return new (p) T[n]();
    }

    void release()
    {
        while (blocks)
        {
            Block* page = blocks;
            blocks = blocks->next;
            munmap(page, page->size);
        }
    }

    size_t bucket(void* p) const
    {
        const uintptr_t word = reinterpret_cast<uintptr_t>(p);
        return ((word >> 3) ^ (word >> 16)) & (capacity - 1);
    }

    Node* visit(void* object)
    {
        if (!object) return nullptr;
        if (capacity)
            for (Node* n = buckets[bucket(object)]; n; n = n->bucketNext)
                if (n->object == object) return n;
        // Already marked *before* this pass means reachable without Java.
        if (GC_is_marked(object)) return nullptr;
        GC_set_mark_bit(object);
        if (count == capacity)
        {
            capacity = capacity ? 2 * capacity : 256;
            buckets = take<Node*>(capacity);
            for (Node* n = first; n; n = n->next)
            {
                Node*& head = buckets[bucket(n->object)];
                n->bucketNext = head;
                head = n;
            }
        }
        Node*& head = buckets[bucket(object)];
        Node* n = take<Node>();
        n->bucketNext = head;
        n->index = count++;
        n->object = object;
        head = n;
        if (last) last->next = n; else first = n;
        last = n;
        return n;
    }

    void trace(bool publish)
    {
        for (Peer* p = peers; p; p = p->next)
        {
            // Image-resident objects have process lifetime.
            void* object = p->target();
            Node* n = object ? visit(GC_base(object)) : nullptr;
            if (!n || !publish) continue;
            p->candidate = true;
            Root* r = take<Root>();
            *r = Root{roots, n, p->context};
            roots = r;
        }
        // Java adds roots after the ordinary marker drained. Trace their
        // descendants, then any newly enabled dependent values, to a fixed
        // point. Unscanned handle cells must not hide a live value from sweep.
        for (Node* cursor = first; cursor; )
        {
            for (Node* n = cursor; n; n = n->next)
            {
                size_t size;
                if (GC_get_kind_and_size(n->object, &size) == GC_I_PTRFREE) continue;
                for (size_t i = 0; i < size / sizeof(void*); ++i)
                {
                    void* word;
                    std::memcpy(&word, static_cast<char*>(n->object) + i * sizeof(void*), sizeof(word));
                    if (!word) continue;
                    Node* child = visit(GC_base(word));
                    if (publish) connect(n, child);
                }
            }
            Node* scanned = last;
            dn2cpp_java_dependents_locked(this, [](void* ctx, void*, void*, void* value) {
                static_cast<Snapshot*>(ctx)->visit(value);
            });
            cursor = scanned->next;
        }
        if (publish)
            dn2cpp_java_dependents_locked(this, [](void* ctx, void* cell, void* key, void* value) {
                auto* graph = static_cast<Snapshot*>(ctx);
                auto* child = graph->visit(value);
                // A parent which was already marked before the Java pass
                // has no snapshot node. Include every remaining dependency
                // in the conservative peer graph.
                graph->connect(graph->visit(cell), child);
                graph->connect(graph->visit(key), child);
            });
    }

    void connect(Node* from, Node* to)
    {
        if (!from || !to || from == to) return;
        Link* edge = take<Link>();
        *edge = Link{to, from->out};
        from->out = edge;
    }
};

// Work on indices and opaque context pointers only after the world resumes.
// Contract ordinary managed paths between peers. Then find SCCs iteratively
// so deep chains do not consume the collector's or the worker's C stack.
struct Batch
{
    Arguments args;
    std::vector<Component> components;
    std::vector<void*> contexts;
    std::vector<Edge> edges;

    explicit Batch(const Snapshot& graph)
    {
        std::vector<size_t> peer(graph.count, SIZE_MAX), visited(graph.count, SIZE_MAX);
        std::vector<Node*> roots;
        for (Root* r = graph.roots; r; r = r->next)
        {
            size_t& id = peer[r->node->index];
            if (id == SIZE_MAX) { id = roots.size(); roots.push_back(r->node); }
        }
        size_t count = roots.size();
        std::vector<std::vector<size_t>> out(count), in(count);
        std::vector<Node*> pending;
        for (size_t source = 0; source < count; ++source)
        {
            pending.push_back(roots[source]);
            visited[roots[source]->index] = source;
            while (!pending.empty())
            {
                Node* n = pending.back();
                pending.pop_back();
                for (Link* l = n->out; l; l = l->next)
                {
                    size_t id = l->to->index;
                    if (visited[id] == source) continue;
                    visited[id] = source;
                    if (peer[id] == SIZE_MAX) pending.push_back(l->to);
                    else { out[source].push_back(peer[id]); in[peer[id]].push_back(source); }
                }
            }
        }

        std::vector<size_t> order, stack, next(count), group(count, SIZE_MAX);
        std::vector<bool> seen(count);
        for (size_t root = 0; root < count; ++root)
        {
            if (seen[root]) continue;
            seen[root] = true;
            stack.push_back(root);
            while (!stack.empty())
            {
                size_t n = stack.back();
                if (next[n] == out[n].size()) { order.push_back(n); stack.pop_back(); continue; }
                size_t child = out[n][next[n]++];
                if (!seen[child]) { seen[child] = true; stack.push_back(child); }
            }
        }
        while (!order.empty())
        {
            size_t root = order.back();
            order.pop_back();
            if (group[root] != SIZE_MAX) continue;
            size_t id = components.size();
            components.push_back(Component{0, nullptr});
            group[root] = id;
            stack.push_back(root);
            while (!stack.empty())
            {
                size_t n = stack.back();
                stack.pop_back();
                for (size_t parent : in[n])
                    if (group[parent] == SIZE_MAX) { group[parent] = id; stack.push_back(parent); }
            }
        }

        size_t total = 0;
        for (Root* r = graph.roots; r; r = r->next)
        {
            ++components[group[peer[r->node->index]]].count;
            ++total;
        }
        contexts.resize(total);
        for (Component& c : components)
        {
            total -= c.count;
            c.contexts = contexts.data() + total;
            c.count = 0;
        }
        for (Root* r = graph.roots; r; r = r->next)
        {
            Component& c = components[group[peer[r->node->index]]];
            c.contexts[c.count++] = r->context;
        }
        for (size_t i = 0; i < count; ++i)
            for (size_t j : out[i])
                if (group[i] != group[j]) edges.push_back(Edge{group[i], group[j]});
        std::sort(edges.begin(), edges.end(), [](const Edge& a, const Edge& b) {
            return a.source == b.source ? a.destination < b.destination : a.source < b.source;
        });
        edges.erase(std::unique(edges.begin(), edges.end(), [](const Edge& a, const Edge& b) {
            return a.source == b.source && a.destination == b.destination;
        }), edges.end());
        args = Arguments{components.size(), components.data(), edges.size(), edges.data()};
    }
};

Callback callback;
sem_t available;
Snapshot pending;
Batch* current;
bool active, finishing;
thread_local bool dispatching;

struct Waiters
{
    std::mutex mutex;
    std::condition_variable finished;
};
Waiters& waiters()
{
    static Waiters* queue = new Waiters;
    return *queue;
}

void dispatch()
{
    GC_stack_base stack;
    if (GC_get_stack_base(&stack) != GC_SUCCESS) std::abort();
    int status = GC_register_my_thread(&stack);
    if (status != GC_SUCCESS && status != GC_DUPLICATE) std::abort();
    for (;;)
    {
        while (sem_wait(&available) != 0)
            if (errno != EINTR) std::abort();
        Snapshot snapshot;
        locked([&] { snapshot = pending; pending = Snapshot{}; });
        Batch* batch = new Batch(snapshot);
        snapshot.release();
        locked([&] { current = batch; });
        // The SDK signals its own JNI worker here. Finish can run either
        // synchronously or later on a different registered managed thread.
        dispatching = true;
        callback(&batch->args);
        dispatching = false;
    }
}

template<class F> void when_ready(F action)
{
    for (;;)
    {
        bool done = false;
        locked([&] { done = action(); });
        if (done) return;
        if (dispatching)
            dn2cpp_fail("JavaMarshal callback attempted to wait on its own batch");
        Waiters& q = waiters();
        std::unique_lock<std::mutex> guard(q.mutex);
        q.finished.wait(guard, [] {
            bool ready;
            locked([&] { ready = !active; });
            return ready;
        });
    }
}
} // namespace

int32_t dn2cpp_java_initialize(intptr_t address)
{
    if (!address) return 0;
    static std::mutex init;
    std::lock_guard<std::mutex> guard(init);
    if (callback || sem_init(&available, 0, 0) != 0) return 0;
    std::thread(dispatch).detach();
    locked([&] { callback = reinterpret_cast<Callback>(address); });
    return 1;
}

intptr_t dn2cpp_java_alloc_cross_reference(Dn2CppObject* target, intptr_t context)
{
    if (!target) return 0;
    prune_cleared();
    Peer* p = new (std::nothrow) Peer{};
    if (!p) return 0;
    p->token = reinterpret_cast<intptr_t>(dn2cpp_java_take_cell().cell);
    p->context = reinterpret_cast<void*>(context);
    p->hidden = GC_HIDE_POINTER(target);
    locked([&] { p->next = peers; peers = p; });
    GC_reachable_here(target);
    return p->token;
}

int32_t dn2cpp_java_try_get_context(intptr_t handle, intptr_t* context)
{
    if (!context) return 0;
    bool found = false;
    locked([&] {
        Peer* p = *find_peer(handle);
        *context = p ? reinterpret_cast<intptr_t>(p->context) : 0;
        found = p != nullptr;
    });
    return found;
}

Dn2CppObject* dn2cpp_java_target(intptr_t handle)
{
    Dn2CppObject* target = nullptr;
    locked([&] {
        Peer* p = *find_peer(handle);
        if (p) target = static_cast<Dn2CppObject*>(p->target());
    });
    return target;
}

Dn2CppObject* dn2cpp_java_set_target(intptr_t handle, Dn2CppObject* target, Dn2CppObject** expected)
{
    Dn2CppObject* previous = nullptr;
    when_ready([&] {
        Peer* p = *find_peer(handle);
        if (p && p->candidate) return false;
        if (p)
        {
            previous = static_cast<Dn2CppObject*>(p->target());
            if (!expected || *expected == previous) p->hidden = GC_HIDE_POINTER(target);
        }
        return true;
    });
    GC_reachable_here(target);
    return previous;
}

void dn2cpp_java_release(intptr_t handle)
{
    Peer* removed = nullptr;
    when_ready([&] {
        Peer** p = find_peer(handle);
        if (*p && (*p)->candidate) return false;
        removed = *p;
        if (removed) *p = removed->next;
        return true;
    });
    delete removed;
}

void dn2cpp_java_mark_end_locked()
{
    if (!peers) return;
    Snapshot graph{};
    graph.trace(callback && !active);
    if (!graph.roots) { graph.release(); return; }
    pending = graph;
    active = true;
    if (sem_post(&available) != 0) std::abort();
}

void dn2cpp_java_finish(void* args, uintptr_t count, const Dn2CppGCHandle* handles)
{
    Batch* batch = nullptr;
    locked([&] {
        if (!current || &current->args != args || finishing || (count && !handles)) return;
        for (uintptr_t i = 0; i < count; ++i)
        {
            Peer* p = *find_peer(reinterpret_cast<intptr_t>(handles[i].cell));
            if (!p || !p->candidate || p->released) return;
            p->released = true;
        }
        finishing = true;
        batch = current;
    });
    if (!batch) dn2cpp_fail("JavaMarshal.FinishCrossReferenceProcessing: invalid batch or handle");

    // Registration can allocate and can itself collect. Keep the batch active
    // until the last link is installed, including during nested collections.
    prune_cleared();
    Cleared* dead = nullptr;
    for (uintptr_t i = 0; i < count; ++i)
    {
        Dn2CppObject* target = dn2cpp_java_target(reinterpret_cast<intptr_t>(handles[i].cell));
        auto* item = static_cast<Cleared*>(GC_MALLOC_UNCOLLECTABLE(sizeof(Cleared)));
        if (!item) std::abort();
        *item = Cleared{dead, GC_HIDE_POINTER(target), 0};
        if (GC_register_long_link(reinterpret_cast<void**>(&item->hidden), target) != GC_SUCCESS)
            std::abort();
        dead = item;
    }
    Peer* removed = nullptr;
    locked([&] {
        while (dead)
        {
            Cleared* item = dead;
            dead = item->next;
            item->generation = generation;
            item->next = cleared;
            cleared = item;
        }
        if (count) ++generation;
        for (Peer** slot = &peers; *slot;)
        {
            Peer* p = *slot;
            p->candidate = false;
            if (!p->released) { slot = &p->next; continue; }
            *slot = p->next;
            p->next = removed;
            removed = p;
        }
        current = nullptr;
        active = finishing = false;
    });
    while (removed)
    {
        Peer* p = removed;
        removed = p->next;
        dn2cpp_gchandle_free_value({reinterpret_cast<Dn2CppGCHandleCell*>(p->token)});
        delete p;
    }
    delete batch;
    Waiters& q = waiters();
    std::lock_guard<std::mutex> guard(q.mutex);
    q.finished.notify_all();
}

uint64_t dn2cpp_java_weak_generation_locked()
{
    return generation;
}

bool dn2cpp_java_weak_cleared_locked(const void* target, uint64_t version)
{
    if (!target || version == generation) return false;
    for (Cleared* p = cleared; p; p = p->next)
        if (p->generation >= version && p->hidden == GC_HIDE_POINTER(target)) return true;
    return false;
}

void* dn2cpp_java_read_after_bridge(void* (*readLocked)(void*), void* slot)
{
    void* result = nullptr;
    when_ready([&] {
        if (active) return false;
        result = readLocked(slot);
        return true;
    });
    return result;
}
#endif
