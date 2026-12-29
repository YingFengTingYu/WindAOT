# JNI thread and reference checks

The header `platform/android/dn2cpp_android_jni.h` uses C++11 and JNI 1.6.
It does not start a VM or register entry points. The application owns the VM.
Use `dn2cpp_android::java_vm(env)` while a Java call is active and no exception
is pending. Pass the resulting `JavaVM*` and an owned global reference to a
worker, synchronizing ownership in the application.

```cpp
using namespace dn2cpp_android;
bool run(ScopedEnv& scope, const WeakGlobalRef<jobject>& receiver)
{
    if (!scope || scope.pending()) return false;
    auto local = receiver.lock(scope.get());
    if (!local) return false;
    // Use local.get() on this thread while local and scope are alive.
    return true;
}
```

Construct `ScopedEnv scope(vm, AttachMode::Daemon)` on the worker. Omit the
second argument for normal attachment. Check `scope.pending()` after the call.
Native workers must handle a Java exception on this thread before detaching,
including from a failed reference allocation. See `Worker::run` in the probe for explicit transfer of a Throwable
through a global reference to the joining Java caller. A Java native entry
instead returns immediately with its exception pending. The header never
clears or describes exceptions. An unhandled exception on a thread attached
by the scope is diagnosed before detach and cannot propagate to another
thread automatically.

* `ScopedEnv` borrows existing attachments, even when the requested daemon
  mode differs. Its status is the JNI return code. A nested scope borrows
  the outer attachment. Destroy thread-bound scopes in reverse order.
* `LocalRef<T>(env, owned)` takes a local reference. Use
  `LocalRef<T>::copy(env, borrowed)` for a Java parameter. Move locals only
  on the same thread and within the same active frame. Destroy other owners
  before `frame.pop(std::move(result))` moves one result out of a pushed frame.
* `GlobalRef<T>(env, value)` and `WeakGlobalRef<T>(env, value)` allocate new
  handles. A weak handle can outlive its referent. Use `lock(env)` and keep
  the returned local alive during access. Check both the result and pending
  exception state. Never share a `JNIEnv*` between threads.
* `release()` transfers ownership to the caller. Explicit global `reset()`
  retains the handle on attachment failure so the caller can retry. Dispose
  of all globals before VM shutdown. Avoid process-static owners.

## Reproduce

Use Python 3.11+, JDK 21 and an x64 MSVC developer shell or Linux x64 with a
C++11 compiler. Choose a new output directory. The optional NDK argument
also builds four Android API 24 shared libraries.

```sh
python -B evaluation/AndroidJni/check.py --jdk /path/to/jdk --out /path/to/check --ndk /path/to/android-ndk-r27d
```

The desktop probe uses `-Xcheck:jni` and a bounded explicit collection test.
Android checks cover C++11 compilation, linkage, ELF architecture and exported
JNI methods. They do not run ART or an Android device. Results are written
to `report.json`.

See [Android JNI tips](https://developer.android.com/ndk/guides/jni-tips),
[JNI invocation](https://docs.oracle.com/en/java/javase/21/docs/specs/jni/invocation.html)
and [JNI references](https://docs.oracle.com/en/java/javase/21/docs/specs/jni/functions.html#weak-global-references).
