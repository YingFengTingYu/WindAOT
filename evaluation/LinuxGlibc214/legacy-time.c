#define _GNU_SOURCE
#include <stdio.h>
#include <sys/time.h>
#include <time.h>
#include <sched.h>
#include <stdlib.h>
#include <string.h>
int main(int argc,char**argv) {
 if(argc<2)return 2;
 if(!strcmp(argv[1],"gettimeofday")){struct timeval tv; if(gettimeofday(&tv,0))return 3;printf("gettimeofday ok %ld\n",tv.tv_sec);}
 else if(!strcmp(argv[1],"time")){time_t t=time(0);printf("time ok %ld\n",t);}
 else if(!strcmp(argv[1],"getcpu")){int c=sched_getcpu();printf("sched_getcpu %d\n",c);}
 else if(!strcmp(argv[1],"clock")){struct timespec t;if(clock_gettime(CLOCK_REALTIME,&t))return 3;printf("clock_gettime ok %ld\n",t.tv_sec);}
 else if(!strcmp(argv[1],"maps")){char b[512];FILE*f=fopen("/proc/self/maps","r");if(!f)return 3;while(fgets(b,sizeof b,f))if(strstr(b,"vsyscall")||strstr(b,"vdso"))fputs(b,stdout);fclose(f);}
 else return 2;return 0;
}
