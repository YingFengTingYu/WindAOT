#pragma once

#include <string>
#include <vector>

// Match System.Private.CoreLib's LibraryNameVariation.Unix for .so and .dylib.
// This is the import-by-name search. NativeLibrary.Load(path) stays exact.
inline std::vector<std::string> dn2cpp_so_library_names(const std::string& name,
    const std::string& suffix = ".so")
{
    if (name.empty() || name[0] == '/')
        return { name };

    // The first occurrence is matched ignoring case, but must end the
    // name or be followed by a dot. "foo.socket" still needs a suffix.
    bool suffixed = false;
    for (std::size_t i = 0; i + suffix.size() <= name.size(); ++i)
    {
        std::size_t j = 0;
        for (; j < suffix.size(); ++j)
        {
            const char c = name[i + j];
            if ((c >= 'A' && c <= 'Z' ? c + 'a' - 'A' : c) != suffix[j])
                break;
        }
        if (j == suffix.size())
        {
            suffixed = i + j == name.size() || name[i + j] == '.';
            break;
        }
    }
    const bool simple = name.find('/') == std::string::npos;
    const std::string extended = name + suffix;
    const std::string& first = suffixed ? name : extended;
    const std::string& second = suffixed ? extended : name;
    if (simple)
        return { first, "lib" + first, second, "lib" + second };
    return { first, second };
}

// NativeAOT NativeLibrary.LoadBySearch checks both locations for one
// spelling before trying the next. A later unsuffixed executable beside
// the process must not mask a system library (e.g. Android's "log").
template<class TryLoad>
inline void* dn2cpp_search_so(const std::string& name, const std::string& directory,
    bool assemblyOnly, TryLoad tryLoad, const std::string& suffix = ".so")
{
    for (const std::string& candidate : dn2cpp_so_library_names(name, suffix))
    {
        if (!directory.empty())
            if (void* handle = tryLoad(directory + candidate))
                return handle;
        if (!assemblyOnly)
            if (void* handle = tryLoad(candidate))
                return handle;
    }
    return nullptr;
}
