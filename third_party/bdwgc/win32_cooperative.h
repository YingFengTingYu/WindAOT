/* Windows 8.x app-family stop protocol. Included from win32_threads.c.
 * The allocation lock freezes membership and GC_do_blocking transitions.
 * The separate gate protects parked stacks, including the interval between
 * back-to-back collections. A mutator never takes the allocator lock while
 * holding the gate. No unregistered native thread participates in marking.
 */
#if !defined(GC_DISABLE_INCREMENTAL) || !defined(GC_NO_THREADS_DISCOVERY) || defined(PARALLEL_MARK)
# error The app-family collector requires explicit registration and serial, full collections
#endif

static SRWLOCK GC_wind_gate = SRWLOCK_INIT;
static CONDITION_VARIABLE GC_wind_changed = CONDITION_VARIABLE_INIT;
/* Only the collector waits for progress. Parking another thread must not
   wake the entire set of mutators that have already parked. */
static CONDITION_VARIABLE GC_wind_progress = CONDITION_VARIABLE_INIT;
static volatile AO_t GC_wind_owner;

STATIC void GC_wind_park(ptr_t arg GC_ATTR_UNUSED, void *ctx GC_ATTR_UNUSED)
{
    DWORD id = GetCurrentThreadId();
    GC_thread t;
    volatile word here = 0;

    AcquireSRWLockExclusive(&GC_wind_gate);
    if (GC_wind_owner != 0) {
        /* The collector holds the allocation lock throughout the request.
           A thread entering GC_register_my_thread may not be in the table. */
        t = GC_threads[THREAD_TABLE_INDEX(id)];
        while (t != NULL && t->id != id) t = t->tm.next;
        if (t != NULL && !t->wind_callback_idle && t->thread_blocked_sp == NULL) {
            t->wind_parked_sp = (ptr_t)&here;
            WakeAllConditionVariable(&GC_wind_progress);
        }
        /* A registration or a return from GC_do_blocking also needs the
           allocator lock. Sleep through the pause instead of spinning. */
        while (GC_wind_owner != 0)
            SleepConditionVariableSRW(&GC_wind_changed, &GC_wind_gate,
                                      INFINITE, 0);
        if (t != NULL) t->wind_parked_sp = NULL;
    }
    ReleaseSRWLockExclusive(&GC_wind_gate);
}

GC_API void GC_CALL GC_wind_poll(void)
{
    DWORD owner = (DWORD)AO_load_acquire(&GC_wind_owner);
    if (owner != 0 && owner != GetCurrentThreadId())
        GC_with_callee_saves_pushed(GC_wind_park, NULL);
}

/* A callback can return to an OS thread pool that never polls. Keep
   the registration and thread-local free lists until thread exit, but
   never scan an executor's changing stack between callbacks. Reentry
   waits for any current collection before touching managed storage. */
GC_API void GC_CALL GC_wind_set_callback_idle(int idle)
{
    GC_thread t;
    DCL_LOCK_STATE;
    LOCK();
    t = GC_lookup_thread_inner(GetCurrentThreadId());
    CHECK_LOOKUP_MY_THREAD(t);
    GC_ASSERT(t->thread_blocked_sp == NULL && t->wind_parked_sp == NULL);
    t->wind_callback_idle = idle != 0;
    UNLOCK();
}

GC_INNER void GC_wind_lock(void)
{
    unsigned spins = 0;
    /* EnterCriticalSection alone would strand a mutator behind the
       collector. Check for a stop request even during allocator contention. */
    while (!TryEnterCriticalSection(&GC_allocate_ml)) {
        GC_wind_poll();
        if (++spins < 256) {
            YieldProcessor();
        } else {
            AcquireSRWLockExclusive(&GC_wind_gate);
            if (!GC_wind_owner)
                SleepConditionVariableSRW(&GC_wind_changed, &GC_wind_gate, 1, 0);
            ReleaseSRWLockExclusive(&GC_wind_gate);
            spins = 0;
        }
    }
}

GC_INNER void GC_start_world(void)
{
    GC_ASSERT((DWORD)GC_wind_owner == GetCurrentThreadId());
    AO_store_release(&GC_wind_owner, 0);
    WakeAllConditionVariable(&GC_wind_changed);
    ReleaseSRWLockExclusive(&GC_wind_gate);
}

STATIC GC_bool GC_wind_ready(DWORD id)
{
    int i;
    for (i = 0; i < THREAD_TABLE_SZ; ++i) {
        GC_thread t;
        for (t = GC_threads[i]; t != NULL; t = t->tm.next) {
            if (t->stack_base && t->id != id && !KNOWN_FINISHED(t)
                && !t->wind_callback_idle && !t->thread_blocked_sp && !t->wind_parked_sp)
                return FALSE;
        }
    }
    return TRUE;
}

GC_INNER GC_bool GC_wind_pause(void)
{
    DWORD id = GetCurrentThreadId();
    ULONGLONG deadline = GetTickCount64() + 50;
    GC_ASSERT(I_HOLD_LOCK());
    AcquireSRWLockExclusive(&GC_wind_gate);
    AO_store_release(&GC_wind_owner, (AO_t)id);
    WakeAllConditionVariable(&GC_wind_changed);
    while (!GC_wind_ready(id)) {
        ULONGLONG now = GetTickCount64();
        if (now >= deadline) {
            /* A foreign call may be waiting on a lock held by a parked
               thread. No stack can be skipped. Defer the whole collection. */
            GC_start_world();
            return FALSE;
        }
        SleepConditionVariableSRW(&GC_wind_progress, &GC_wind_gate,
                                  (DWORD)(deadline - now), 0);
    }
    return TRUE; /* Hold the gate until GC_start_world. */
}

GC_INNER void GC_stop_world(void)
{
    /* Normal collections already paused before clearing marks. The explicit
       stop API has no failure result and cannot safely return on timeout. */
    if ((DWORD)GC_wind_owner != GetCurrentThreadId() && !GC_wind_pause())
        ABORT("Timed out requesting an explicit cooperative GC stop");
}
