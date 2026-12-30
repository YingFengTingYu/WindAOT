#!/usr/bin/env bash
# Run both production GC configurations on the same Bionic root as probe.py.
set -euo pipefail
p=$(cd "$(dirname "$0")" && pwd)
root=$(realpath "${1:?verified Bionic root from runtime.py}")
qemu=$(realpath "${2:?qemu-riscv64}")
out=$(realpath -m "${3:?new output directory}")
ndk=$(realpath "${4:?Android NDK r27d}")
cc=$ndk/toolchains/llvm/prebuilt/linux-x86_64/bin/clang
grep -Eq '^Pkg.Revision = 27\.3\.13750724[[:space:]]*$' "$ndk/source.properties"
(cd "$p" && python3 -B -c 'import pathlib, sys, runtime; runtime.verify(pathlib.Path(sys.argv[1]))' "$root")
mkdir "$out"
cd "$out"
ulimit -c 0
gc="$p/../../UnityGCArchitecture"
flags=(--target=riscv64-none-linux-android35 -D__BIONIC_NO_PAGE_SIZE_MACRO
       -fPIE -pie -Wl,-z,max-page-size=16384 -Wl,-z,common-page-size=16384)
for backend in unity upstream; do
    if [[ -x "$cc" ]]; then
        CC="$cc" GC_BACKEND="$backend" bash "$gc/build-native.sh" "$backend" "${flags[@]}"
    else
        # The Windows NDK under WSL needs Windows input paths. Keep the
        # output relative to the working directory for both compilers.
        src=$(wslpath -m "$(realpath "$gc/../..")")
        dir=$src/third_party/bdwgc
        options=(-DTHREAD_LOCAL_ALLOC -DUSE_SPIN_LOCK -DUSE_COMPILER_TLS)
        if [[ $backend == upstream ]]; then
            dir+=-upstream
            options=(-DMANUAL_VDB)
        fi
        "$ndk/toolchains/llvm/prebuilt/windows-x86_64/bin/clang.exe" "${flags[@]}" \
            -O2 -std=gnu11 -pthread -DGC_THREADS -DGC_BUILTIN_ATOMIC -DNO_EXECUTE_PERMISSION \
            "${options[@]}" "-I$dir/include" "$dir/extra/gc.c" \
            "$src/evaluation/UnityGCArchitecture/probe.c" -ldl -o "$backend"
        chmod +x "$backend"
    fi
    for bits in 128 256 512; do
        cpu="rv64,v=true,vlen=$bits,elen=64,vext_spec=v1.0,zba=true,zbb=true,zbs=true"
        RUNS=${RUNS:-3} bash "$gc/check.sh" "$backend" env -i LANG=C TZ=UTC PATH=/usr/bin:/bin \
            HOME="$out" TMPDIR="$out" ANDROID_ROOT=/system ANDROID_DATA=/data \
            unshare --user --map-current-user --net -- "$qemu" -cpu "$cpu" -L "$root" \
            -E LD_LIBRARY_PATH=/system/lib64 > "$backend-$bits.out" 2> "$backend-$bits.err"
        echo "$backend VLEN=$bits"
        tail -n 1 "$backend-$bits.out"
    done
done
sha256sum unity upstream *.out *.err > SHA256SUMS
