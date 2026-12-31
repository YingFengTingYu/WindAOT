#include <windows.h>
#include <cstdio>
#include <cwchar>
#include <thread>

#ifdef LOAD_HOST_DLL
typedef int (__stdcall *ReadFn)();
typedef int (__stdcall *MainFn)(int, wchar_t**);
#else
extern "C" int ReadStarts();
extern "C" int __managed__Main(int, wchar_t**);
#endif

int __cdecl wmain(int argc, wchar_t** argv)
{
#ifdef LOAD_HOST_DLL
    HMODULE library = LoadLibraryW(L"CustomNativeMain.dll");
    if (!library) return 3;
    ReadFn ReadStarts = reinterpret_cast<ReadFn>(GetProcAddress(library, "ReadStarts"));
    MainFn __managed__Main = reinterpret_cast<MainFn>(GetProcAddress(library, "__managed__Main"));
    if (!ReadStarts || !__managed__Main) return 4;
#endif
    if (argc == 2 && std::wcscmp(argv[1], L"race") == 0)
    {
        int a = 0, b = 0;
        std::thread first([&]() { a = ReadStarts(); });
        std::thread second([&]() { b = ReadStarts(); });
        first.join();
        second.join();
        if (a != 1 || b != 1) return 5;
    }
    else if (argc == 1 && (ReadStarts() != 1 || ReadStarts() != 1))
        return 6;

    wchar_t name[] = L"host \x03a9", text[] = L"\x96ea", empty[] = L"", spaced[] = L"x y";
    wchar_t* args[] = {name, text, empty, spaced, nullptr};
    int result = __managed__Main(4, args);
    std::printf("returned to native host with %d\n", result);
    return result;
}
