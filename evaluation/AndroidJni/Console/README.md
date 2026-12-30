# Android console host checks

The probe replaces only the managed program entry with a small C++ test.
The real AndroidHost.cpp template is expanded with the application name
ConsoleProbe. The Java fixture provides the same nativeMain and onOutput
signatures without Android UI dependencies.

The embedded cases use a separate class path containing only example.embed.Embedded.
The fixture registers windaot_android_run as launch on that class and checks
normal return, worker output, exception identity and duplicate startup.

Use Python 3.11 or newer. Run the POSIX test on Linux with a C++11 compiler
and JDK 17 or 21. CXX may point to an alternative compiler. Each case runs
in its own JVM with -Xcheck:jni. Use a fresh output directory.

```sh
python3 -B evaluation/AndroidJni/Console/check_console.py --jdk /path/to/jdk --out /path/to/host
```

The checks cover real working directory changes, UTF-8 arguments and output,
empty and invalid inputs, startup failures, re-entry, daemon attachment,
throwable identity and two concurrent errors. The drain case returns from
the native program while a Java notification is still running. The caller
must receive the failure from that in-flight callback. The prior case expects
one diagnostic and verifies that cleanup preserves an existing Java exception.

For a cross-link check on either Windows or Linux x64, supply NDK r27d.
The driver checks the ELF class, target machine and both JNI entry points on
four API 24 targets. This step does not run Android or build an APK.

```sh
python -B evaluation/AndroidJni/Console/check_console.py --ndk /path/to/android-ndk-r27d --out /path/to/linked
```

Compare the inputs in the two report.json files. Both builds use the same
expanded C++ template. See [Android JNI exception rules](https://developer.android.com/ndk/guides/jni-tips#exceptions)
and [Throwable.addSuppressed](https://developer.android.com/reference/java/lang/Throwable#addSuppressed(java.lang.Throwable)).
