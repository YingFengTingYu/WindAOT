#define _GNU_SOURCE
#include <stdio.h>
#include <time.h>
#include <pthread.h>
#include <semaphore.h>
#include <dlfcn.h>
#include <unistd.h>
#include <sys/stat.h>
#include <fcntl.h>
#include <stdlib.h>
static sem_t sem;
static void *worker(void *p) { sem_post(&sem); return p; }
int main(void) {
 pthread_t t; struct timespec ts; struct stat s; unsigned char random[32]; void* ret=0;
 if (clock_gettime(CLOCK_MONOTONIC,&ts) || sem_init(&sem,0,0) || pthread_create(&t,0,worker,(void *)1) || sem_wait(&sem) || pthread_join(t,&ret) || ret!=(void *)1) return 1;
 sem_destroy(&sem);
 int fd=open("/dev/urandom",O_RDONLY);
 if(fd<0 || fstat(fd,&s) || read(fd,random,sizeof random)!=sizeof random) return 2;
 close(fd);
 void* lib=dlopen("libc.so.6",RTLD_LAZY); if(!lib || !dlsym(lib,"printf")) return 3; dlclose(lib);
 if(strtol("123",0,10)!=123) return 4;
 puts("PASS: pthread semaphore monotonic clock fstat urandom dlopen strtol");
 return 0;
}
