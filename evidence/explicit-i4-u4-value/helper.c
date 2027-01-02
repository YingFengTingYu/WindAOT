#include <stdint.h>
uint32_t u32value(uint32_t v) {return v ^ 0x80000000u;}
int32_t i32value(int32_t v) {return v ^ INT32_MIN;}
