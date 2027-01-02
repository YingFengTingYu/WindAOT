// A bounded gate in a native TLS destructor runs after managed completion.
#include <pthread.h>
#include <sys/time.h>

static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t release = PTHREAD_COND_INITIALIZER;
static int phase;
static pthread_key_t key;

static void wait_at_exit(void* unused)
{
    (void)unused;
    struct timeval now;
    gettimeofday(&now, NULL);
    struct timespec deadline = { now.tv_sec + 30, now.tv_usec * 1000 };
    pthread_mutex_lock(&lock);
    if (phase == 0) phase = 1;
    while (phase == 1)
    {
        if (pthread_cond_timedwait(&release, &lock, &deadline) != 0)
            phase = -1;
    }
    if (phase == 2) phase = 3;
    pthread_mutex_unlock(&lock);
    pthread_key_delete(key);
}

int ArmNativeExit(void)
{
    if (pthread_key_create(&key, wait_at_exit)) return 0;
    if (!pthread_setspecific(key, &key)) return 1;
    pthread_key_delete(key);
    return 0;
}

int NativeExitPhase(int open)
{
    pthread_mutex_lock(&lock);
    int result = phase;
    if (open && phase != -1)
    {
        phase = 2;
        pthread_cond_signal(&release);
    }
    pthread_mutex_unlock(&lock);
    return result;
}
