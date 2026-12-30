// A peer reachable only through a dependent value must survive the late
// Java mark pass and participate in the bridge graph.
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


namespace
{
struct Component { uintptr_t count; void** contexts; };
struct Edge { uintptr_t from, to; };
struct Arguments { uintptr_t count; Component* components; uintptr_t edgeCount; Edge* edges; };
struct Object : Dn2CppObject { Object* child; };

std::atomic<Arguments*> batch;
Dn2CppDependentHandle head, tail;
Dn2CppGCHandle peers[2];
int context[2];

void check(bool ok, const char* reason)
{
    if (ok) return;
    std::fprintf(stderr, "FAIL %s\n", reason);
    std::abort();
}

Object* make()
{
    auto* p = static_cast<Object*>(dn2cpp_alloc(sizeof(Object)));
    p->type = &dn2cpp_object_type;
    return p;
}

void registered(void (*action)())
{
    GC_stack_base base;
    check(GC_get_stack_base(&base) == GC_SUCCESS, "stack base");
    int status = GC_register_my_thread(&base);
    check(status == GC_SUCCESS || status == GC_DUPLICATE, "thread registration");
    action();
    if (status == GC_SUCCESS) GC_unregister_my_thread();
}

void create()
{
    auto* key = make();
    auto* middle = make();
    auto* value = make();
    value->child = make();
    auto* peer = value->child;
    head = dn2cpp_dependenthandle_alloc(key, middle);
    tail = dn2cpp_dependenthandle_alloc(middle, value);
    peers[0] = dn2cpp_gchandle_from_intptr(
        dn2cpp_java_alloc_cross_reference(key, reinterpret_cast<intptr_t>(&context[0])));
    peers[1] = dn2cpp_gchandle_from_intptr(
        dn2cpp_java_alloc_cross_reference(peer, reinterpret_cast<intptr_t>(&context[1])));
}

void inspect()
{
    Dn2CppObject* middle = nullptr;
    Dn2CppObject* value = nullptr;
    auto* first = dn2cpp_dependenthandle_target_and_dependent(head, &middle);
    auto* second = dn2cpp_dependenthandle_target_and_dependent(tail, &value);
    check(first && first == dn2cpp_gchandle_target(peers[0]), "key");
    check(middle && middle == second && value, "transitive value");
    check(static_cast<Object*>(value)->child == dn2cpp_gchandle_target(peers[1]), "peer identity");
}

void receive(Arguments* args) { batch.store(args); }

Arguments* collect()
{
    GC_gcollect();
    for (int i = 0; i < 5000 && !batch.load(); ++i)
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    auto* args = batch.exchange(nullptr);
    check(args && args->count == 2 && args->edgeCount == 1, "two peers, one dependent edge");
    auto edge = args->edges[0];
    check(edge.from < 2 && edge.to < 2 && edge.from != edge.to, "indices");
    const auto& from = args->components[edge.from];
    const auto& to = args->components[edge.to];
    check(from.count == 1 && from.contexts[0] == &context[0]
        && to.count == 1 && to.contexts[0] == &context[1], "edge direction");
    return args;
}
}

int main()
{
    dn2cpp_runtime_init();
    check(dn2cpp_java_initialize(reinterpret_cast<intptr_t>(&receive)), "initialize");
    std::thread(registered, create).join();
    auto* args = collect();
    GC_gcollect(); // The pending batch still needs all conditional descendants.
    dn2cpp_java_finish(args, 0, nullptr);
    std::thread(registered, inspect).join();
    dn2cpp_java_finish(collect(), 2, peers);
    Dn2CppObject* value = nullptr;
    check(!dn2cpp_dependenthandle_target_and_dependent(head, &value) && !value, "cleared Java key");
    GC_gcollect();
    check(!dn2cpp_dependenthandle_target_and_dependent(tail, &value) && !value, "cleared dependent chain");
    dn2cpp_dependenthandle_free(&head);
    dn2cpp_dependenthandle_free(&tail);
    std::puts("PASS JavaMarshal conditional chain and peer release");
    return 0;
}
