#pragma once

#include "dn2cpp_core.h"
#include <algorithm>
#include <functional>
#include <vector>

// One pointer per receiver run. Keep the emitted order for any runs that
// resolve to the same handle, including aliases across compilation units.
class Dn2CppItfImplIndex
{
    using Range = Dn2CppItfImplRange;
    using Less = std::less<const Dn2CppTypeInfo*>;
    const Dn2CppItfImplImage& image;
    std::vector<const Range*> receivers;

public:
    explicit Dn2CppItfImplIndex(const Dn2CppItfImplImage& data) : image(data)
    {
        receivers.reserve(data.receiverCount);
        for (uint32_t i = 0; i < data.receiverCount; ++i)
            receivers.push_back(&data.receivers[i]);
        std::sort(receivers.begin(), receivers.end(), [](const Range* a, const Range* b) {
            // The ranges themselves belong to the same array.
            return a->type == b->type ? a < b : Less()(a->type, b->type);
        });
    }

    template<class ResolveInterface>
    int32_t lookup(const Dn2CppTypeInfo* type, int32_t slot, ResolveInterface resolve) const
    {
        if (slot < 0)
            return -1;
        auto pos = std::lower_bound(receivers.begin(), receivers.end(), type,
            [](const Range* range, const Dn2CppTypeInfo* key) { return Less()(range->type, key); });
        if (pos == receivers.end() || (*pos)->type != type)
            return -1;
        // A receiver without mappings must never trigger interface dispatch.
        const Dn2CppTypeInfo* itf = resolve();
        for (; pos != receivers.end() && (*pos)->type == type; ++pos)
        {
            const auto& range = **pos;
            for (uint32_t j = 0; j < range.count; ++j)
            {
                const auto& row = image.rows[range.first + j];
                if (image.interfaces[row.interfaceIndex] != itf)
                    continue;
                const auto& map = image.maps[row.mapIndex];
                return slot < map.count ? map.slots[slot] : -1;
            }
        }
        return -1;
    }
};
