/* Standalone Linux regression for both vendored collectors. */
#define GC_NO_THREAD_REDIRECTS
#include <gc.h>
#include <private/gc_atomic_ops.h>
#include <pthread.h>
#include <stdatomic.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sched.h>

#define CHECK(c) do { if (!(c)) { fprintf(stderr, "failed: %s (%d)\n", #c, __LINE__); abort(); } } while (0)
typedef struct node { struct node *next; uintptr_t value; char payload[64]; } node;
static _Atomic int ready, release_workers, finalized;
static void **weak_slot;
static node *shared_root;

static void on_finalize(void *obj, void *data) {
    (void)obj; (void)data;
    atomic_fetch_add(&finalized, 1);
}
static void enter_gc(void) {
    struct GC_stack_base sb;
    CHECK(GC_get_stack_base(&sb) == GC_SUCCESS);
    CHECK(GC_register_my_thread(&sb) == GC_SUCCESS);
}
static void *worker(void *arg) {
    enter_gc();
#ifdef THREAD_LOCAL_ALLOC
    unsigned long long before = GC_get_thread_requested_bytes();
#endif
    /* Keep an interior pointer live on each registered worker. */
    node *head = NULL;
    for (uintptr_t i=1; i<=2000; ++i) {
        node *n = GC_malloc(sizeof *n);
        CHECK(n != NULL);
        n->value = i;
        n->next = head;
        GC_end_stubborn_change(n);
        head = n;
    }
    volatile char *volatile interior = head->payload + 7;
    head = NULL;
#ifdef THREAD_LOCAL_ALLOC
    CHECK(GC_get_thread_requested_bytes() >= before + 2000 * sizeof(node));
#endif
    atomic_fetch_add(&ready, 1);
    /* Contend with the collector, then stop refilling per-thread free lists
     * so a worker cannot starve the thread requesting full collections. */
    for (int batch=0; batch<32 && !atomic_load(&release_workers); ++batch) {
        for (int i=0;i<100;i++) {
            void *p = GC_malloc(96);
            CHECK(p != NULL);
            memset(p, 0x5a, 96);
            GC_reachable_here(p);
        }
        sched_yield();
    }
    while (!atomic_load(&release_workers)) sched_yield();
    node *n = (node *)((char *)interior - offsetof(node,payload) - 7);
    uintptr_t total = 0;
    for (;n;n=n->next) total += n->value;
    CHECK(total == 2001000);
    GC_reachable_here(interior);
    CHECK(GC_unregister_my_thread() == GC_SUCCESS);
    return arg;
}
static void *produce_dead(void *arg) {
    enter_gc();
    void *p = GC_malloc(128);
    CHECK(p != NULL);
    *weak_slot = p;
    CHECK(GC_general_register_disappearing_link(weak_slot,p) == GC_SUCCESS);
    GC_register_finalizer_no_order(p,on_finalize,NULL,NULL,NULL);
    CHECK(GC_unregister_my_thread() == GC_SUCCESS);
    return arg;
}
int main(int argc, char **argv) {
    enum { COUNT=4 };
    pthread_t threads[COUNT];
    const int incremental = argc == 2 && strcmp(argv[1], "incremental") == 0;
    if (argc > 2 || (argc == 2 && !incremental && strcmp(argv[1], "stw") != 0)) {
        fprintf(stderr, "usage: %s [stw|incremental]\n", argv[0]);
        return 2;
    }
    /* GCC/SPARC stores a byte value of 255 but returns bool from the
     * builtin. The adapter must return AO_TS_SET, not 1. */
    volatile AO_TS_t spin = AO_TS_INITIALIZER;
    CHECK(AO_test_and_set_acquire(&spin) == AO_TS_CLEAR);
    CHECK(AO_test_and_set_acquire(&spin) == AO_TS_SET);
    AO_CLEAR(&spin);
    CHECK(AO_test_and_set_acquire(&spin) == AO_TS_CLEAR);
    AO_CLEAR(&spin);
    GC_set_all_interior_pointers(1);
    GC_init();
    GC_allow_register_threads();
    GC_set_finalize_on_demand(1);
    if (incremental) GC_enable_incremental();
    CHECK(!!GC_is_incremental_mode() == incremental);
#ifndef THREAD_LOCAL_ALLOC
    CHECK(GC_get_manual_vdb_allowed());
#endif
    shared_root = GC_malloc(sizeof *shared_root);
    CHECK(shared_root);
    /* Mark a long-lived parent, then add a young child using the same manual
     * write barrier used in generated C++, and run multiple collections. */
    GC_gcollect();
    shared_root->next=GC_malloc(sizeof(node));
    CHECK(shared_root->next);
    shared_root->next->value=0x12345;
    GC_end_stubborn_change(shared_root);
    if (incremental) {
        /* Exercise a real incremental cycle, not just full collections
         * with incremental mode enabled. Start before workers allocate. */
        GC_word before = GC_get_gc_no();
        GC_start_incremental_collection();
        while (GC_collect_a_little()) {}
        CHECK(GC_get_gc_no() > before);
        CHECK(shared_root->next->value == 0x12345);
    }
    GC_word before_workers = GC_get_gc_no();
    for(int i=0;i<COUNT;i++) CHECK(pthread_create(&threads[i],NULL,worker,NULL)==0);
    while(atomic_load(&ready)!=COUNT) sched_yield();
    for(int i=0;i<12;i++) {
        GC_gcollect();
        CHECK(shared_root->next->value==0x12345);
    }
    atomic_store(&release_workers,1);
    for(int i=0;i<COUNT;i++) CHECK(pthread_join(threads[i],NULL)==0);
    CHECK(GC_get_gc_no() >= before_workers + 12);
    weak_slot=GC_malloc_atomic(sizeof(void *));
    CHECK(weak_slot);
    CHECK(pthread_create(&threads[0],NULL,produce_dead,NULL)==0);
    CHECK(pthread_join(threads[0],NULL)==0);
    for(int i=0;i<32 && atomic_load(&finalized)==0;i++) {
        GC_gcollect();
        GC_invoke_finalizers();
    }
    CHECK(atomic_load(&finalized)==1);
    CHECK(*weak_slot==NULL);
    CHECK(!!GC_is_incremental_mode() == incremental);
#ifdef THREAD_LOCAL_ALLOC
    CHECK(GC_get_thread_requested_bytes()>0);
    const char *backend = "unity", *tls = "ok";
#else
    const char *backend = "upstream", *tls = "n/a";
#endif
    printf("PASS pointer=%zu mode=%s threads=%d roots=ok finalization=ok weak=ok TLS-accounting=%s collections=%lu backend=%s\n",
           sizeof(void*), incremental ? "incremental" : "stw", COUNT,
           tls, (unsigned long)GC_get_gc_no(), backend);
    return 0;
}
