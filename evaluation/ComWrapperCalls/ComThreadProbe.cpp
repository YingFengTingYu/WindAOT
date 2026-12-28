#include <cstdint>
#include <thread>

using Query = int32_t (__stdcall *)(void*, const void*, void**);
using Release = uint32_t (__stdcall *)(void*);
using Read = int32_t (__stdcall *)(void*);

extern "C" __declspec(dllexport) int __cdecl run_query(void* source, const void* iid, void** expectedTable)
{
    int result = -1;
    // The first managed operation on this thread is a real CCW QueryInterface,
    // not a callback through a delegate or a managed Thread.Start.
    std::thread other([&]()
    {
        void** unknown = *static_cast<void***>(source);
        void* typed = nullptr;
        if (reinterpret_cast<Query>(unknown[0])(source, iid, &typed) != 0 || !typed) return;
        void** table = *static_cast<void***>(typed);
        if (!table || !table[2]) return;
        if (table == expectedTable && table[3])
            result = reinterpret_cast<Read>(table[3])(typed);
        reinterpret_cast<Release>(table[2])(typed);
    });
    other.join();
    return result;
}
