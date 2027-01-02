#include <windows.h>
#include <atomic>
#include <cstdio>
#include <cstdint>
#include <thread>

static bool simultaneous_first_use(HMODULE image)
{
    typedef int (__stdcall *Check)();
    Check check = reinterpret_cast<Check>(GetProcAddress(image, "CheckThread"));
    if (!check) return false;

    const int count = 8;
    std::thread workers[count];
    std::atomic<int> ready{0};
    std::atomic<bool> go{false};
    int results[count] = {};
    for (int i = 0; i < count; ++i)
    {
        workers[i] = std::thread([&, i] {
            int first = check();
            ++ready;
            while (!go.load()) std::this_thread::yield();
            results[i] = first == 1 ? check() : -5;
        });
    }
    while (ready.load() < count) Sleep(1);
    go.store(true);
    for (auto& worker : workers) worker.join();
    for (int result : results)
        if (result != 100)
        {
            std::printf("Concurrent first use failed: %d\n", result);
            return false;
        }
    return true;
}

int main()
{
    const wchar_t name[] = L"WindowsNativeLibrary.dll";
    HMODULE image = LoadLibraryW(name);
    if (!image || GetProcAddress(image, "main") || GetProcAddress(image, "__managed__Main"))
        return 1;
    typedef int (__stdcall *Visit)(wchar_t*);
    typedef int (__stdcall *Count)();
    Visit visit = reinterpret_cast<Visit>(GetProcAddress(image, "Visit"));
    if (!visit) return 2;

    wchar_t left = 0x96ea, right = 0x96ea;
    int a = 0, b = 0;
    std::thread first([&]() { a = visit(&left); });
    std::thread second([&]() { b = visit(&right); });
    first.join();
    second.join();
    if (left != 0x96e8 || right != 0x96e8 || !((a == 1 && b == 2) || (a == 2 && b == 1)))
        return 3;

    if (!FreeLibrary(image) || GetModuleHandleW(name) != image) return 4;
    HMODULE again = LoadLibraryW(name);
    if (again != image) return 5;
    Count count = reinterpret_cast<Count>(GetProcAddress(again, "VisitCount"));
    if (!count || count() != 2) return 6;
    typedef wchar_t (__stdcall *Echo)(uint8_t, int8_t, uint16_t, int16_t, bool, wchar_t);
    Echo echo = reinterpret_cast<Echo>(GetProcAddress(again, "Echo"));
    if (!echo || echo(240, -9, 51000, -1800, true, 0x96ea) != 0x96ea ||
        echo(240, -9, 51000, -1800, false, 0x96ea) != 0) return 8;
    if (!simultaneous_first_use(again)) return 9;
    if (!FreeLibrary(again)) return 7;
    std::puts("Two native callers, one managed image");
    return 100;
}
