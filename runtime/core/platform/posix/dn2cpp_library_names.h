#pragma once

#include <string>
#include <vector>

// Match System.Private.CoreLib's LibraryNameVariation.Unix for .so targets.
// This is the import-by-name search. NativeLibrary.Load(path) stays exact.
inline std::vector<std::string> dn2cpp_so_library_names(const std::string& name)
{
    if (name.empty() || name[0] == '/')
        return { name };

    // The first occurrence is matched ignoring case, but must end the
    // name or be followed by a dot. "foo.socket" still needs a suffix.
    bool suffixed = false;
    for (std::size_t i = 0; i + 2 < name.size(); ++i)
    {
        if (name[i] == '.' && (name[i + 1] == 's' || name[i + 1] == 'S') &&
            (name[i + 2] == 'o' || name[i + 2] == 'O'))
        {
            suffixed = i + 3 == name.size() || name[i + 3] == '.';
            break;
        }
    }
    const bool simple = name.find('/') == std::string::npos;
    const std::string extended = name + ".so";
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
    bool assemblyOnly, TryLoad tryLoad)
{
    for (const std::string& candidate : dn2cpp_so_library_names(name))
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
