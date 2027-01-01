// The native host imports a symbol from the package before entering .NET.
// The same DLL then serves ByRefArrays' ordinary managed P/Invokes.
extern "C" __declspec(dllimport) void __stdcall None(unsigned char**, int*);
extern "C" int __managed__Main(int, wchar_t**);

int __cdecl wmain(int argc, wchar_t** argv)
{
    unsigned char byte = 1;
    unsigned char* data = &byte;
    int count = 1;
    None(&data, &count);
    if (data || count != 0) return 1;
    return __managed__Main(argc, argv);
}
