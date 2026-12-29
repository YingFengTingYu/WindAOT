#pragma once
#include <cstdint>

struct Record {
    std::uint8_t tag;
    std::uint64_t value;
    void* address;
    std::uint16_t tail;
};

using Callback = std::uint64_t (*)(std::uint64_t);
extern "C" Record change_record(Record input, Callback callback);
