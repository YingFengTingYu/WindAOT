// Standalone C++11 frame pump probe. See README.md for the runtime build.
#include "dn2cpp_core.h"
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <thread>

// This executable has no managed image. The field hooks must never run.
const void* const dn2cpp_metadata_blocks[] = { nullptr };
const Dn2CppMetadataImage dn2cpp_metadata_image{};
const std::size_t dn2cpp_metadata_block_count = 0;
const Dn2CppTypeRegEntry dn2cpp_type_registry[] = { {} };
const Dn2CppTypeRegistryInfo dn2cpp_type_registry_info{};
const Dn2CppTypeBind dn2cpp_type_binds[] = { {} };
const int32_t dn2cpp_type_bind_count = 0;
const Dn2CppAssemblyRegEntry dn2cpp_assembly_registry[] = { {} };
const int32_t dn2cpp_assembly_registry_count = 0;
const Dn2CppDelegateReflEntry dn2cpp_delegate_refl_registry[] = { {} };
const int32_t dn2cpp_delegate_refl_registry_count = 0;
const Dn2CppGvmRowDispatch dn2cpp_gvm_row_dispatch[] = { {} };
const int32_t dn2cpp_gvm_row_dispatch_count = 0;
const Dn2CppVirtualMethodRange* const dn2cpp_virtual_method_ranges[] = { nullptr };
const int32_t dn2cpp_virtual_method_range_count = 0;
const Dn2CppMethodIndexRows<Dn2CppVirtualMethodRow> dn2cpp_virtual_method_index{};
const Dn2CppVirtualMethodDescription dn2cpp_virtual_method_descriptions[] = { {} };
const Dn2CppTypeInfo* const dn2cpp_virtual_method_owners[] = { nullptr };
const Dn2CppItfImplImage dn2cpp_itf_impl_image = {};
const Dn2CppRenamedSlotBody dn2cpp_renamed_slot_bodies[] = { {} };
const int32_t dn2cpp_renamed_slot_body_count = 0;
const Dn2CppBclMessage dn2cpp_bcl_messages[] = { {} };
const int32_t dn2cpp_bcl_message_count = 0;
const int32_t dn2cpp_exception_get_message_slot = -1;
const Dn2CppRuntimeTemplate* const dn2cpp_runtime_templates = nullptr;
const int32_t dn2cpp_runtime_template_count = 0;
bool dn2cpp_argument_exception_store(Dn2CppObject*, Dn2CppString*, Dn2CppObject*) { std::abort(); }
bool dn2cpp_object_disposed_exception_store(Dn2CppObject*, Dn2CppString*) { std::abort(); }

namespace {
std::thread::id owner;
std::atomic<int> published{0}, resumed{0}, nextFrame{0}, wrongThread{0};

void check_owner()
{
    if (std::this_thread::get_id() != owner)
        ++wrongThread;
}

void completed(Dn2CppObject*, Dn2CppTask*)
{
    check_owner();
    ++published;
}

void next(void*)
{
    check_owner();
    ++nextFrame;
}

void resume(void*)
{
    check_owner();
    ++resumed;
    dn2cpp_sched_post(next, nullptr);
}

void unexpected_fault(const char*, Dn2CppObject*) { std::abort(); }

bool check(const char* phase, Dn2CppTask* task, int expected, int nested)
{
    int status = task->status.load();
    auto active = dn2cpp_timer_active_count();
    std::printf("%s status=%d active=%lld published=%d resumed=%d next=%d foreign=%d\n",
                phase, status, static_cast<long long>(active), published.load(), resumed.load(),
                nextFrame.load(), wrongThread.load());
    return status == (expected ? DN2CPP_TASK_SUCCEEDED : DN2CPP_TASK_PENDING)
        && active == 1 - expected && published == expected && resumed == expected
        && nextFrame == nested && wrongThread == 0;
}

bool run()
{
    using namespace std::chrono;
    owner = std::this_thread::get_id();
    dn2cpp_set_boundary_exception_sink(unexpected_fault);
    if (!dn2cpp_boundary_sink_installed()) return false;
    dn2cpp_sched_pump();
    auto* timer = dn2cpp_task_delay(30);
    dn2cpp_task_add_completion_action(timer, timer, completed);
    dn2cpp_task_on_completed(timer, resume, nullptr, false, true);

    // Give an independent deadline worker time to publish incorrectly.
    std::this_thread::sleep_for(milliseconds(200));
    bool ok = check("off-frame", timer, 0, 0);
    dn2cpp_sched_pump();
    ok = check("frame-1", timer, 1, 0) && ok;
    dn2cpp_sched_pump();
    ok = check("frame-2", timer, 1, 1) && ok;

    // A nested blocking drain on a threaded target still observes wall time.
    auto start = steady_clock::now();
    dn2cpp_task_block(dn2cpp_task_delay(30));
    bool waited = steady_clock::now() - start >= milliseconds(20);
    std::printf("blocking=%d\n", waited ? 1 : 0);
    dn2cpp_set_boundary_exception_sink(nullptr);
    return ok && waited && !dn2cpp_boundary_sink_installed();
}
}

int main()
{
    Dn2CppTaskEntryScope entry;
    dn2cpp_runtime_init();
    int rc = run() ? 0 : 1;
    dn2cpp_main_exit(rc);
    return rc;
}
