#pragma once

#include <cstdint>
#include <cstring>
#include <memory>
#include <mutex>
#include <string>

namespace dn2cpp_icu_locale
{
using Collator = std::shared_ptr<void>;

// Published collators are immutable. Keep a bounded number of locales live,
// with a lease across calls so eviction cannot invalidate an in-flight read.
template<typename Open>
Collator acquire(const char16_t* name, int32_t length, bool ignoreCase, Open open)
{
    struct Entry
    {
        std::u16string name;
        bool ignoreCase = false;
        Collator handle;
    };
    struct Cache
    {
        std::mutex mutex;
        Entry entries[16];
        unsigned next = 0;
    };
    // Process-lifetime cache, also available to late managed finalizers.
    static Cache* const cache = new Cache;
    std::lock_guard<std::mutex> lock(cache->mutex);
    for (const auto& entry : cache->entries)
        if (entry.handle && entry.ignoreCase == ignoreCase && entry.name.size() == static_cast<size_t>(length)
            && (length == 0 || std::memcmp(entry.name.data(), name, static_cast<size_t>(length) * sizeof(char16_t)) == 0))
            return entry.handle;
    auto handle = open();
    if (handle)
    {
        Entry& entry = cache->entries[cache->next++ % 16];
        entry.name.assign(name, static_cast<size_t>(length));
        entry.ignoreCase = ignoreCase;
        entry.handle = handle;
    }
    return handle;
}
}
