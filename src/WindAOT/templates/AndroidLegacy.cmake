# Include after project() and before adding the runtime. r16b sets
# CMAKE_SYSTEM_VERSION to 1 and reports Clang 3.8 even though it ships 5.0.
# Check the NDK inputs and the actual compiler output instead.
function(_windaot_android_legacy)
    if(NOT ANDROID OR NOT ANDROID_TOOLCHAIN STREQUAL "clang"
       OR NOT CMAKE_C_COMPILER_ID STREQUAL "Clang" OR NOT CMAKE_CXX_COMPILER_ID STREQUAL "Clang"
       OR NOT ANDROID_STL STREQUAL "c++_static")
        message(FATAL_ERROR "Legacy Android requires NDK Clang and ANDROID_STL=c++_static.")
    endif()
    set(ndk "${ANDROID_NDK}")
    file(STRINGS "${ndk}/source.properties" revision REGEX "^Pkg[.]Revision *= *[0-9]+")
    file(REAL_PATH "${CMAKE_TOOLCHAIN_FILE}" toolchain)
    file(REAL_PATH "${ndk}/build/cmake/android.toolchain.cmake" expected)
    if(NOT revision MATCHES "= *16[.]1[.]4479499$"
       OR NOT toolchain STREQUAL expected
       OR NOT CMAKE_C_COMPILER STREQUAL ANDROID_C_COMPILER
       OR NOT CMAKE_CXX_COMPILER STREQUAL ANDROID_CXX_COMPILER)
        message(FATAL_ERROR "Use the original NDK r16b (16.1.4479499) CMake toolchain and Clang binaries.")
    endif()
    if(NOT ANDROID_ABI STREQUAL _abi OR NOT CMAKE_ANDROID_ARCH_ABI STREQUAL _abi)
        message(FATAL_ERROR "Legacy Android export requires ANDROID_ABI=${_abi}.")
    endif()
    if(DN2CPP_RUNTIME_EXPORT)
        message(FATAL_ERROR "Build the runtime from source for this legacy Android ABI and API.")
    endif()
    if(DEFINED ANDROID_CPP_FEATURES AND NOT " ${ANDROID_CPP_FEATURES} " MATCHES " exceptions ")
        message(FATAL_ERROR "Legacy Android requires exceptions in ANDROID_CPP_FEATURES.")
    endif()

    set(bytes 4)
    set(private_id "")
    set(extra_flags "")
    set(link_flags "-Wl,--as-needed" "-Wl,--no-undefined" "-Wl,--gc-sections")
    if(_abi STREQUAL "armeabi")
        set(cpu armv5)
        set(private_id 100)
        set(isa "defined(__arm__) && defined(__ARM_ARCH_5TE__) && defined(__SOFTFP__) &&
            !defined(__ARM_FP) && !defined(__ARM_PCS_VFP) && !defined(__thumb__)")
        # gold merges the API stub's ARMv7 attributes into ARMv5TE output.
        # Preserve the input objects' attributes by selecting the NDK's BFD.
        set(bfd "${ANDROID_TOOLCHAIN_ROOT}/arm-linux-androideabi/bin/ld.bfd${ANDROID_TOOLCHAIN_SUFFIX}")
        if(NOT ANDROID_ARM_MODE STREQUAL "arm" OR ANDROID_ARM_NEON OR NOT EXISTS "${bfd}")
            message(FATAL_ERROR "armeabi needs ANDROID_ARM_MODE=arm, no NEON and the r16b BFD linker.")
        endif()
        list(APPEND link_flags "-fuse-ld=${bfd}")
        # check_linker_flag runs a fresh project with r16b's default gold.
        # The BFD selected above does not implement --icf.
        set(DN2CPP_LINKER_HAS_ICF OFF PARENT_SCOPE)
    elseif(_abi STREQUAL "armeabi-v7a")
        set(cpu arm32)
        if(NOT ANDROID_ARM_NEON)
            message(FATAL_ERROR "armeabi-v7a requires ANDROID_ARM_NEON=ON before project().")
        endif()
        set(isa "defined(__arm__) && defined(__ARM_ARCH_7A__) && defined(__ARM_NEON) &&
            !defined(__ARM_PCS_VFP) && !defined(__SOFTFP__) && !defined(__ARM_FEATURE_IDIV)")
    elseif(_abi STREQUAL "arm64-v8a")
        set(cpu arm64)
        set(bytes 8)
        set(isa "defined(__aarch64__) && __ARM_ARCH == 8 && defined(__ARM_NEON) &&
            !defined(__ARM_FEATURE_ATOMICS) && !defined(__ARM_FEATURE_CRYPTO)")
    elseif(_abi STREQUAL "x86")
        set(cpu x86)
        set(isa "defined(__i686__) && defined(__SSSE3__) && !defined(__SSE4_1__) && !defined(__POPCNT__)")
    elseif(_abi STREQUAL "x86_64")
        set(cpu x64)
        set(bytes 8)
        # r16b defaults to SSE4.2 + POPCNT but omits CMPXCHG16B.
        set(extra_flags "-mcx16")
        set(isa "defined(__x86_64__) && defined(__SSE4_2__) && defined(__POPCNT__) &&
            defined(__GCC_HAVE_SYNC_COMPARE_AND_SWAP_16)")
    elseif(_abi STREQUAL "mips")
        set(cpu mips)
        set(private_id 101)
        set(isa "defined(__MIPSEL__) && __mips == 32 && defined(_ABIO32) && _MIPS_SIM == _ABIO32 &&
            __mips_isa_rev == 1 && defined(__mips_hard_float) && __mips_fpr == 32 && !defined(__mips_nan2008)")
    elseif(_abi STREQUAL "mips64")
        set(cpu mips64)
        set(bytes 8)
        set(private_id 102)
        set(isa "defined(__MIPSEL__) && __mips == 64 && defined(_ABI64) && _MIPS_SIM == _ABI64 &&
            __mips_isa_rev == 6 && defined(__mips_hard_float) && __mips_fpr == 64 && defined(__mips_nan2008)")
    else()
        message(FATAL_ERROR "Unsupported legacy Android ABI: ${_abi}")
    endif()
    if(NOT _arch STREQUAL cpu OR NOT CMAKE_SIZEOF_VOID_P EQUAL bytes)
        message(FATAL_ERROR "Legacy Android ${_abi} requires ${cpu} with ${bytes}-byte pointers.")
    endif()

    # r16b silently substitutes 19 for 20, 24 for 25 and 21 for low 64-bit requests.
    if(NOT WINDAOT_MIN_OS MATCHES "^[1-9][0-9]*$" OR WINDAOT_MIN_OS LESS 16 OR WINDAOT_MIN_OS GREATER 27
       OR (bytes EQUAL 8 AND WINDAOT_MIN_OS LESS 21)
       OR NOT ANDROID_PLATFORM_LEVEL STREQUAL WINDAOT_MIN_OS
       OR NOT ANDROID_NATIVE_API_LEVEL STREQUAL WINDAOT_MIN_OS
       OR NOT ANDROID_PLATFORM STREQUAL "android-${WINDAOT_MIN_OS}"
       OR (DEFINED CACHE{ANDROID_PLATFORM} AND NOT "$CACHE{ANDROID_PLATFORM}" STREQUAL ANDROID_PLATFORM)
       OR NOT IS_DIRECTORY "${ndk}/platforms/android-${WINDAOT_MIN_OS}/arch-${ANDROID_SYSROOT_ABI}")
        message(FATAL_ERROR "Legacy Android ${_abi} needs exact API ${WINDAOT_MIN_OS}, NDK selected ${ANDROID_PLATFORM}. Use 16..27 (64-bit 21..27) excluding aliases 20 and 25.")
    endif()
    # Test both languages. The collector and native dependencies compile as C.
    string(REPLACE "\n" " " isa "${isa}")
    set(source "
        #include <sys/cdefs.h>
        #if !defined(__ANDROID__) || !defined(__BIONIC__) || __ANDROID_API__ != ${WINDAOT_MIN_OS} || __clang_major__ != 5
        #error Wrong r16b compiler or Bionic API
        #endif
        #if __BYTE_ORDER__ != __ORDER_LITTLE_ENDIAN__ || __SIZEOF_POINTER__ != ${bytes} || !(${isa})
        #error Wrong CPU or calling convention
        #endif
        #if defined(__AVX__) || defined(__AES__) || defined(__BMI__) || defined(__BMI2__) || defined(__PCLMUL__)
        #error Beyond the Android x86 baseline
        #endif")
    include(CMakePushCheckState)
    include(CheckCSourceCompiles)
    include(CheckCXXSourceCompiles)
    cmake_push_check_state(RESET)
    set(CMAKE_REQUIRED_FLAGS "${extra_flags}")
    set(CMAKE_REQUIRED_LINK_OPTIONS ${link_flags})
    set(CMAKE_TRY_COMPILE_CONFIGURATION "${CMAKE_BUILD_TYPE}")
    unset(_legacy_c CACHE)
    unset(_legacy_cxx CACHE)
    check_c_source_compiles("${source}
        int main(void) { return 0; }" _legacy_c)
    check_cxx_source_compiles("${source}
        #include <jni.h>
        #include <stdexcept>
        static long long counter;
        int main() {
            try {
                if (__atomic_add_fetch(&counter, 1, __ATOMIC_SEQ_CST)) throw std::runtime_error(\"probe\");
            } catch (const std::exception&) { return JNI_OK; }
            return JNI_ERR;
        }" _legacy_cxx)
    cmake_pop_check_state()
    if(NOT _legacy_c OR NOT _legacy_cxx)
        message(FATAL_ERROR "Cannot compile and link the r16b ${_abi} API ${WINDAOT_MIN_OS} baseline. Check C/C++ flags, exceptions and atomic support.")
    endif()
    if(cpu MATCHES "^mips(64)?$")
        # Highway does not define a MIPS target. Use the runtime's scalar
        # vector operations without advertising hardware acceleration.
        set(DN2CPP_USE_HIGHWAY OFF PARENT_SCOPE)
    endif()
    if(private_id)
        add_compile_definitions(DN2CPP_EXPERIMENTAL_ANDROID_ARCH=${private_id})
    endif()
    if(extra_flags)
        add_compile_options("${extra_flags}")
    endif()
    # r16b already supplies -latomic, the ABI's libc++.a linker script
    # (including the ARM unwinder) and the O32 mips-r1 library directory.
    # --as-needed drops the old clang++ driver's unused system libstdc++.
    if(cpu STREQUAL "x64" OR cpu STREQUAL "arm64")
        list(APPEND link_flags "-Wl,-z,max-page-size=16384" "-Wl,-z,common-page-size=16384")
    endif()
    add_link_options(${link_flags})
    set(DN2CPP_SHARED ON CACHE BOOL "" FORCE)
    if("${_android_library}" STREQUAL "")
        add_compile_definitions(DN2CPP_ANDROID_JNI)
    endif()
endfunction()

_windaot_android_legacy()
