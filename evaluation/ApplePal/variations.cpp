// The search order is testable without an Apple SDK or a real shared library.
#include "../../runtime/core/platform/posix/dn2cpp_library_names.h"
#include <iostream>

int main()
{
    using Names = std::vector<std::string>;
    auto variations = [](const std::string& name) {
        return dn2cpp_so_library_names(name, ".dylib");
    };
    if (variations("x") != Names{"x.dylib", "libx.dylib", "x", "libx"}) return 1;
    if (variations("x.DyLiB.1") != Names{"x.DyLiB.1", "libx.DyLiB.1", "x.DyLiB.1.dylib", "libx.DyLiB.1.dylib"}) return 2;
    if (variations("dir/x") != Names{"dir/x.dylib", "dir/x"}) return 3;
    if (variations("dir/x.dylib") != Names{"dir/x.dylib", "dir/x.dylib.dylib"}) return 4;
    if (variations("/usr/lib/libc.dylib") != Names{"/usr/lib/libc.dylib"}) return 5;
    if (variations("x.dylibrary.dylib")[0] != "x.dylibrary.dylib.dylib") return 6;
    int sdk = 0, local = 0;
    auto load = [&](const std::string& path) -> void* {
        if (path == "libx.dylib") return &sdk;
        if (path == "/app/x") return &local;
        return nullptr;
    };
    if (dn2cpp_search_so("x", "/app/", false, load, ".dylib") != &sdk) return 7;
    if (dn2cpp_search_so("x", "/app/", true, load, ".dylib") != &local) return 8;
    std::cout << "PASS .dylib library search order\n";
}
