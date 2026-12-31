#include <sys/stat.h>
#include <fcntl.h>
#include <unistd.h>
#include <stdio.h>
#include <stdint.h>
#include <errno.h>
#include <string.h>
int main(void) {
 const char *path="/tmp/probe64"; const off_t off=((off_t)1<<32)+17; struct stat st;
 int fd=open(path,O_CREAT|O_EXCL|O_RDWR,0600);
 printf("sizeof(off_t)=%zu sizeof(st_size)=%zu fd=%d\n",sizeof(off_t),sizeof(st.st_size),fd);
 if(fd<0)return 1;
 off_t got=lseek(fd,off,SEEK_SET); printf("seek=%lld expected=%lld errno=%d\n",(long long)got,(long long)off,errno);
 ssize_t n=pwrite(fd,"m",1,off); printf("write=%zd errno=%d\n",n,errno);
 int r=fstat(fd,&st);printf("fstat=%d st_size=%lld errno=%d\n",r,(long long)st.st_size,errno);
 off_t end=lseek(fd,0,SEEK_END);printf("seek-end=%lld errno=%d\n",(long long)end,errno);
 close(fd);unlink(path);return r!=0||st.st_size!=off+1;
}
