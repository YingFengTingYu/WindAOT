// Test entry for already-built application objects on an unpackaged PC.
// This executable never ships in the AppX. It cannot test sandbox policy.
#include <windows.h>
#include <roapi.h>
#include <string>

extern "C" int windaot_windows_main(int, wchar_t**);

static std::wstring root, path;
extern "C" const wchar_t* windaot_package_path(bool image)
{
    return image ? path.c_str() : root.c_str();
}

int wmain(int argc, wchar_t** argv)
{
    if (FAILED(RoInitialize(RO_INIT_MULTITHREADED))) return 121;
    path = argv[0];
    root = path.substr(0, path.find_last_of(L"\\/"));
    int status = windaot_windows_main(argc, argv);
    RoUninitialize();
    return status;
}
