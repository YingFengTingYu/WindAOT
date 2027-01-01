#define _FILE_OFFSET_BITS 64
#include <sys/syscall.h>
#include <linux/stat.h>
#include <sys/stat.h>
#include <fcntl.h>
#include <stdint.h>
#include <stdio.h>
#include <unistd.h>
#include <errno.h>
#include <string.h>
struct ktimespec {int64_t sec,nsec;};
int main(void){char path[96];snprintf(path,sizeof(path),"/tmp/wind-bionic-time64-%d",getpid());int fd=open(path,O_CREAT|O_EXCL|O_RDWR,0600);if(fd<0)return 1;int r=0;struct ktimespec ts[2]={{2272233845LL,0},{2272233845LL,0}};struct statx st={0};if(lseek(fd,4294967313LL,SEEK_SET)!=4294967313LL||write(fd,"x",1)!=1)r=2;else if(syscall(SYS_utimensat_time64,AT_FDCWD,path,ts,0)<0) {perror("utimensat_time64");r=3;}else if(syscall(SYS_statx,AT_FDCWD,path,0,STATX_BASIC_STATS,&st)<0){perror("statx");r=4;}else{printf("size=%llu mtime=%lld time_t=%zu\n",(unsigned long long)st.stx_size,(long long)st.stx_mtime.tv_sec,sizeof(time_t));if(st.stx_size!=4294967314ULL||st.stx_mtime.tv_sec!=2272233845LL)r=5;} close(fd);unlink(path);return r;}
