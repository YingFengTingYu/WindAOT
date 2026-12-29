# Task delays and host frame dispatch

WindAOT is based on [dn2cpp](https://github.com/takuma-komatsu/dn2cpp). Its sole purpose is to support older platforms.

Run from the repository root on Linux x64 with .NET 11, a matching WindAOT build, CMake, Ninja and a C++11 compiler. Use a fresh output directory.

```sh
out="$PWD/artifacts/delay-dispatch"
dotnet build evaluation/DelayDispatch -c Release --artifacts-path "$out/dotnet" -o "$out/il"
dotnet "$out/il/DelayDispatch.dll"
windaot "$out/il/DelayDispatch.dll" --platform linux --target x64 --jobs 1 -o "$out/project"
cmake -S "$out/project" -B "$out/native" -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build "$out/native" --target app --parallel 1
timeout 8 "$out/native/bin/DelayDispatch"
```

Both runs should print `detached=2 resumed=1 canceled=1 raced=16 errors=0`. The managed probe pumps only its own synchronization context. A delay can finish or be canceled in the race. Each await must resume exactly once, and shutdown must leave the outstanding 30-second timer behind.

The standalone C++ probe uses the same runtime with a host exception sink and an empty managed image.

```sh
cmake -S runtime -B "$out/frame" -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_CXX_STANDARD=11 -DDN2CPP_PCH=OFF -DDN2CPP_APP_NAME=DelayFrames \
  -DDN2CPP_APP_DIR="$PWD/evaluation/DelayDispatch" \
  -DDN2CPP_RUNTIME_EXPORT="$out/native/dn2cpp-targets.cmake"
cmake --build "$out/frame" --parallel 1
timeout 8 "$out/frame/DelayFrames"
```

The delay remains pending between frames. The first pump publishes it and resumes the callback on the owner thread. The second pump runs its nested post. Expect `foreign=0` on all three lines and `blocking=1` at the end. The probe checks a lower bound for a blocking wait and prints no elapsed times.
