#include <cstdio>
#include <thread>

extern "C" int __managed__Main(int, wchar_t**);
extern "C" int GC_thread_is_registered();
extern "C" void dn2cpp_native_callback_prologue();
extern "C" void dn2cpp_set_native_callback_gc_registration(int);

static bool probe(int expected)
{
    int before = -1;
    int after = -1;
    // Use a fresh foreign thread each time. A thread already registered by
    // managed entry cannot distinguish a prior opt-in from a new publication.
    std::thread worker([&]() {
        before = GC_thread_is_registered();
        dn2cpp_native_callback_prologue();
        after = GC_thread_is_registered();
    });
    worker.join();
    std::printf("foreign thread registration %d -> %d\n", before, after);
    return before == 0 && after == expected;
}

int __cdecl wmain(int argc, wchar_t** argv)
{
    if (argc != 2) return 41;
    wchar_t start[] = L"start";
    wchar_t* first[] = {argv[0], start, nullptr};
    if (__managed__Main(2, first) != 100) return 42;
    dn2cpp_set_native_callback_gc_registration(0);
    if (!probe(0)) return 43;
    int result = __managed__Main(argc, argv);
    if (result != 100) return result;
    dn2cpp_set_native_callback_gc_registration(0);
    if (!probe(1)) return 44;
    return 100;
}
