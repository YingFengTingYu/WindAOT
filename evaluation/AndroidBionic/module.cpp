#include "record.h"

extern "C" Record change_record(Record input, Callback callback) {
    input.value = callback(input.value);
    input.tail += input.tag;
    return input;
}
