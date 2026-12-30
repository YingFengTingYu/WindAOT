// Host-side consumer of the SDK's native JavaMarshal callback ABI.
#include "dn2cpp_java_marshal.h"
#include <gc.h>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <thread>

// This executable has no managed image. A call to a generated field writer
// would be a test failure. All GC, handle and bridge code comes from runtime/.
const void* const dn2cpp_metadata_blocks[] = { nullptr };
const Dn2CppMetadataImage dn2cpp_metadata_image{};
const std::size_t dn2cpp_metadata_block_count = 0;
const Dn2CppTypeRegEntry dn2cpp_type_registry[] = { {} };
const Dn2CppTypeRegistryInfo dn2cpp_type_registry_info{};
const Dn2CppTypeBind dn2cpp_type_binds[] = { {} };
const int32_t dn2cpp_type_bind_count = 0;
const Dn2CppAssemblyRegEntry dn2cpp_assembly_registry[] = { {} };
const int32_t dn2cpp_assembly_registry_count = 0;
const Dn2CppGvmRowDispatch dn2cpp_gvm_row_dispatch[] = { {} };
const int32_t dn2cpp_gvm_row_dispatch_count = 0;
const Dn2CppVirtualMethodRange* const dn2cpp_virtual_method_ranges[] = { nullptr };
const int32_t dn2cpp_virtual_method_range_count = 0;
const Dn2CppMethodIndexRows<Dn2CppVirtualMethodRow> dn2cpp_virtual_method_index{};
const Dn2CppVirtualMethodDescription dn2cpp_virtual_method_descriptions[] = { {} };
const Dn2CppTypeInfo* const dn2cpp_virtual_method_owners[] = { nullptr };
const Dn2CppBclMessage dn2cpp_bcl_messages[] = { {} };
const int32_t dn2cpp_bcl_message_count = 0;
const int32_t dn2cpp_exception_get_message_slot = -1;
const Dn2CppRuntimeTemplate* const dn2cpp_runtime_templates = nullptr;
const int32_t dn2cpp_runtime_template_count = 0;
bool dn2cpp_argument_exception_store(Dn2CppObject*, Dn2CppString*, Dn2CppObject*) { std::abort(); }

#if !defined(__ANDROID__)
Dn2CppObject* dn2cpp_gchandle_internal_get_bridge_wait(intptr_t handle);
#endif

namespace
{
struct Component { uintptr_t count; void** contexts; };
struct Edge { uintptr_t from, to; };
struct Arguments { uintptr_t count; Component* components; uintptr_t edgeCount; Edge* edges; };
struct Object : Dn2CppObject { Object *first, *second; };

void check(bool ok, const char* what)
{
    if (ok) return;
    std::fprintf(stderr, "FAIL %s\n", what);
    std::abort();
}

template<class F> void await(F ready, const char* message)
{
    for (int i = 0; i < 3000; ++i)
    {
        if (ready()) return;
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    check(false, message);
}

// No stale conservative roots from building or inspecting a graph on the
// collecting thread. Every worker is registered with the actual collector.
template<class F> void registered(F f)
{
    GC_stack_base base;
    check(GC_get_stack_base(&base) == GC_SUCCESS, "stack base");
    int registration = GC_register_my_thread(&base);
    check(registration == GC_SUCCESS || registration == GC_DUPLICATE, "thread registration");
    f();
    if (registration == GC_SUCCESS) GC_unregister_my_thread();
}

std::atomic<Arguments*> batch;
std::atomic<int> calls, finalized;
std::atomic<bool> started, returned, synchronous;
int context[4];
Dn2CppGCHandle handles[4], strong, shortWeak, longWeak;
intptr_t reader, survivor;

void receive(Arguments* args)
{
    check(args && !batch.load(), "concurrent batches");
    if (++calls == 1)
    {
        GC_gcollect();
        dn2cpp_java_finish(args, 0, nullptr);
        synchronous = true;
        return;
    }
    batch.store(args);
}

Object* make()
{
    auto* p = static_cast<Object*>(dn2cpp_alloc(sizeof(Object)));
    p->type = &dn2cpp_object_type;
    return p;
}

void create()
{
    Object* objects[] = {make(), make(), make(), make()};
    // A <-> B, B -> ordinary nodes -> C, C -> atomic bytes resembling
    // a reference to A. D is rooted independently by a normal handle.
    objects[0]->first = objects[1];
    objects[1]->first = objects[0];
    Object* tail = objects[1]->second = make();
    for (int i = 0; i < 1024; ++i) tail = tail->first = make();
    tail->first = objects[2];
    auto** bytes = static_cast<Object**>(dn2cpp_alloc_atomic(sizeof(void*)));
    *bytes = objects[0];
    objects[2]->first = reinterpret_cast<Object*>(bytes);
    strong = dn2cpp_gchandle_alloc(objects[3], nullptr, 2);
    intptr_t ctx = 0;
    check(!dn2cpp_java_try_get_context(dn2cpp_gchandle_to_intptr(strong), &ctx), "ordinary handle");
    auto extra = dn2cpp_java_alloc_cross_reference(objects[0], 0);
    check(dn2cpp_java_try_get_context(extra, &ctx) && ctx == 0, "opaque null context");
    check(dn2cpp_gchandle_internal_compare_exchange(extra, objects[1], objects[0]) == objects[0]
       && dn2cpp_gchandle_internal_get(extra) == objects[1], "tracking compare-exchange");
    dn2cpp_gchandle_internal_set(extra, nullptr);
    check(!dn2cpp_gchandle_internal_get(extra), "set null");
    dn2cpp_gchandle_internal_free(extra);
    shortWeak = dn2cpp_gchandle_alloc(objects[2], nullptr, 0);
    longWeak = dn2cpp_gchandle_alloc(objects[2], nullptr, 1);
    reader = dn2cpp_weakslot_alloc(objects[0], 0);
    survivor = dn2cpp_weakslot_alloc(objects[2], 0);
    GC_register_finalizer_no_order(objects[2], [](void*, void*) { ++finalized; }, nullptr, nullptr, nullptr);
    for (int i = 0; i < 4; ++i)
    {
        intptr_t token = dn2cpp_java_alloc_cross_reference(objects[i], reinterpret_cast<intptr_t>(&context[i]));
        handles[i] = dn2cpp_gchandle_from_intptr(token);
        check(dn2cpp_java_try_get_context(token, &ctx) && ctx == reinterpret_cast<intptr_t>(&context[i]), "GetContext");
        check(dn2cpp_gchandle_target(handles[i]) == objects[i], "tracking target");
        check(dn2cpp_gchandle_internal_get(token) == objects[i], "internal target");
    }
}

void inspect(Arguments* args)
{
    check(args->count == 2 && args->edgeCount == 1, "SCC and edge counts");
    Edge edge = args->edges[0];
    check(edge.from < 2 && edge.to < 2 && edge.from != edge.to, "edge indices");
    Component ab = args->components[edge.from], c = args->components[edge.to];
    check(ab.count == 2 && c.count == 1 && c.contexts[0] == &context[2], "B -> C through ordinary nodes");
    check((ab.contexts[0] == &context[0] && ab.contexts[1] == &context[1])
       || (ab.contexts[0] == &context[1] && ab.contexts[1] == &context[0]), "A/B cycle");
}
} // namespace

int main()
{
    dn2cpp_runtime_init();
    GC_set_finalize_on_demand(1);
    auto fn = reinterpret_cast<intptr_t>(&receive);
    check(!dn2cpp_java_initialize(0), "null callback");
    check(dn2cpp_java_initialize(fn) && !dn2cpp_java_initialize(fn), "one-shot initialization");
    std::thread([] { registered(create); }).join();
    GC_gcollect();
    await([] { return synchronous.load(); }, "synchronous finish with nested collection");
    GC_gcollect();
    await([] { return batch.load() != nullptr; }, "first asynchronous callback");
    inspect(batch.load());
    std::thread waiting([] {
        registered([] {
            started = true;
            check(!dn2cpp_gchandle_internal_get_bridge_wait(reader), "weak reader after finish");
            returned = true;
        });
    });
    await([] { return started.load(); }, "reader started");
    GC_gcollect();
    GC_invoke_finalizers();
    std::this_thread::sleep_for(std::chrono::milliseconds(20));
    check(calls == 2 && !returned && !finalized, "in-flight collection and reader wait");
    // Java retains the C peer but not the A/B cycle. Release A and B,
    // then test C independently in the next asynchronous batch.
    dn2cpp_java_finish(batch.exchange(nullptr), 2, handles);
    waiting.join();
    std::thread([] { registered([] {
        auto* c = dn2cpp_gchandle_internal_get_bridge_wait(survivor);
        check(c && c == dn2cpp_gchandle_target(handles[2]), "surviving identity");
        check(c == dn2cpp_gchandle_target(shortWeak) && c == dn2cpp_gchandle_target(longWeak), "live weak handles");
    }); }).join();
    GC_gcollect();
    await([] { return batch.load() != nullptr; }, "second callback");
    Arguments* args = batch.exchange(nullptr);
    check(args->count == 1 && args->components[0].count == 1
          && args->components[0].contexts[0] == &context[2] && !args->edgeCount, "only C");
    dn2cpp_java_finish(args, 1, handles + 2);
    check(!dn2cpp_gchandle_target(shortWeak) && !dn2cpp_gchandle_target(longWeak), "both weak kinds nulled");
    check(!dn2cpp_gchandle_internal_get_bridge_wait(survivor), "weak slot nulled");
    check(!finalized, "no premature finalization");
    intptr_t ctx = 0;
    check(!dn2cpp_java_try_get_context(dn2cpp_gchandle_to_intptr(handles[2]), &ctx), "dead context");
    auto token = dn2cpp_gchandle_to_intptr(handles[3]);
    dn2cpp_gchandle_free(handles + 3);
    check(!dn2cpp_java_try_get_context(token, &ctx) && dn2cpp_gchandle_target(strong), "explicit release");
    dn2cpp_gchandle_free(&strong);
    dn2cpp_gchandle_free(&shortWeak);
    dn2cpp_gchandle_free(&longWeak);
    for (int i = 0; i < 10 && !finalized; ++i) { GC_gcollect(); GC_invoke_finalizers(); }
    check(finalized == 1 && calls == 3, "deferred finalization");
    std::puts("PASS JavaMarshal SCC=2 edges=1 batches=3 weak=short,long wait=1 finalizers=1");
    return 0;
}
