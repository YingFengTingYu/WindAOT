#include <stdint.h>
uint32_t u32(uint32_t* v) {uint32_t old=*v; *v=0xfedcba98u; return old;}
int32_t i32(int32_t* v) {int32_t old=*v; *v=-12345678; return old;}
uint32_t out32(uint32_t* v) {*v=0xfedcba98u; return 77u;}
