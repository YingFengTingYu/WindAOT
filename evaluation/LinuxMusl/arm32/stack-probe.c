/* Standalone musl/QEMU stack discovery control; no WindAOT or GC linked. */
#define _GNU_SOURCE
#include <pthread.h>
#include <stdio.h>
int main(void) {
    pthread_attr_t attr;
    void *stack = NULL;
    size_t size = 0;
    int error = pthread_getattr_np(pthread_self(), &attr);
    if (!error) {
        error = pthread_attr_getstack(&attr, &stack, &size);
        pthread_attr_destroy(&attr);
    }
    printf("ret=%d stack=%p size=%zu\n", error, stack, size);
    return error != 0;
}
