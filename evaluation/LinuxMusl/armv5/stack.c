#define _GNU_SOURCE
#include <pthread.h>
#include <stdio.h>
int main(void) { pthread_attr_t a; void *stack; size_t size; int r=pthread_getattr_np(pthread_self(),&a); if(r)return 1; r=pthread_attr_getstack(&a,&stack,&size); if(r||!stack||!size)return 2; printf("main stack available, pointer=%zu\n",sizeof(void*)); pthread_attr_destroy(&a); return 0; }
