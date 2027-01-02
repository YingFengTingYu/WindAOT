/* Exercise the collector's atomic word operations and its dirty bitmap. */
#include <stdio.h>
#define AO_REQUIRE_CAS
#include <private/gc_atomic_ops.h>
#ifndef GC_THREADS
#error The native collector must export GC_THREADS to its consumers
#endif

int main(void)
{
    volatile AO_t words[2] = { (AO_t)-1, 0x13579bdf };
    void *p;
    /* A too-wide add carries into the sentinel. The same sentinel also
       makes a too-wide CAS compare against the wrong value. */
    if (AO_fetch_and_add1(words) != (AO_t)-1 || words[0] != 0 || words[1] != 0x13579bdf)
        return 1;
    if (!AO_compare_and_swap(words, 0, 1) || words[0] != 1 || words[1] != 0x13579bdf)
        return 2;
    AO_or(words, 2);
    if (words[0] != 3 || words[1] != 0x13579bdf)
        return 3;
    GC_INIT();
    GC_enable_incremental();
    p = GC_malloc(1024);
    if (!p || !GC_is_incremental_mode())
        return 4;
    GC_end_stubborn_change(p);
    GC_gcollect();
    GC_reachable_here(p);
    printf("GC %x, %u-byte words\n", GC_get_version(), (unsigned)sizeof(AO_t));
    return 0;
}
