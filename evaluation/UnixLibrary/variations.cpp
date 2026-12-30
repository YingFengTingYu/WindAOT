// Compile as C++11. No shared objects or device are needed to check ordering.
#include "../../runtime/core/platform/posix/dn2cpp_library_names.h"
#include <iostream>

int main()
{
    typedef std::vector<std::string> Names;
    if (dn2cpp_so_library_names("log") != Names{"log.so", "liblog.so", "log", "liblog"}) return 1;
    if (dn2cpp_so_library_names("libz") != Names{"libz.so", "liblibz.so", "libz", "liblibz"}) return 2;
    if (dn2cpp_so_library_names("z.so") != Names{"z.so", "libz.so", "z.so.so", "libz.so.so"}) return 3;
    if (dn2cpp_so_library_names("z.SO.1") != Names{"z.SO.1", "libz.SO.1", "z.SO.1.so", "libz.SO.1.so"}) return 4;
    if (dn2cpp_so_library_names("./path/name") != Names{"./path/name.so", "./path/name"}) return 5;
    if (dn2cpp_so_library_names("dir/name.so") != Names{"dir/name.so", "dir/name.so.so"}) return 6;
    if (dn2cpp_so_library_names("/lib/x") != Names{"/lib/x"}) return 7;
    if (dn2cpp_so_library_names("x.socket")[0] != "x.socket.so") return 8;
    if (dn2cpp_so_library_names("x.socket.so")[0] != "x.socket.so.so") return 9;
    if (dn2cpp_so_library_names("") != Names{""}) return 10;
    Names visited;
    int system = 0, shadow = 0;
    auto lookup = [&](const std::string& path) -> void* {
        visited.push_back(path);
        if (path == "liblog.so") return &system;
        if (path == "/app/log") return &shadow;
        return nullptr;
    };
    if (dn2cpp_search_so("log", "/app/", false, lookup) != &system ||
        visited != Names{"/app/log.so", "log.so", "/app/liblog.so", "liblog.so"}) return 11;
    visited.clear();
    if (dn2cpp_search_so("log", "/app/", true, lookup) != &shadow ||
        visited != Names{"/app/log.so", "/app/liblog.so", "/app/log"}) return 12;
    visited.clear();
    if (dn2cpp_search_so("log", "", false, lookup) != &system ||
        visited != Names{"log.so", "liblog.so"}) return 13;
    visited.clear();
    if (dn2cpp_search_so("log", "", true, lookup) || !visited.empty()) return 14;
    std::cout << "PASS .so library search order\n";
}
