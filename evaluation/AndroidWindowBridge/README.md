# Window bridge desktop regression

Run from the repository root with Python 3 and a desktop JDK 17 or 21.
Use an x64 MSVC Developer Command Prompt on Windows, or set `CXX` to a
C++11 compiler on Linux. Choose a new output directory.

```sh
python -B evaluation/AndroidWindowBridge/check_bridge.py --jdk <jdk-directory> --out <new-directory>
```

The check builds the unmodified `AndroidWindow.cpp` template and a small JNI
test library. It launches a JVM with `-Xcheck:jni` and records source hashes,
the library hash, JDK version and result in `report.json`. Unexpected JVM
diagnostics fail the check.

The Java fixture implements the Activity's JNI signatures. The native
window double reuses the types in `AndroidWindowSurface` and checks row
pitches, untouched padding and reference ownership. Tests cover UTF-16
round trips, retry after queue overflow, touch coalescing, token ownership,
pause and surface replacement, permission event payloads, daemon attachment,
Java exception identity, destruction during a callback and weak peer GC.

The queue tests fill all 256 slots and distinguish an incoming move from a
queued move. They check that the only surface dimensions survive a burst of
touches, a short read still returns the same text, and another input between
polls cannot turn every poll into an overflow notification.

The fixture uses simulated permission replies and an in-memory buffer.
Android UI rendering, IME behavior and platform permission handling require
separate Android integration tests.
