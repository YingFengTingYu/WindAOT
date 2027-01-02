include(CheckCXXSourceCompiles)
include(CMakePushCheckState)

# Test the compiler's lowering of the operations in dn2cpp_system_threading.cpp.
# Native word operations do not imply native byte and halfword operations.
# This only checks linkage. GC and signal slots have separate lock-free checks.
function(dn2cpp_atomic_libraries result)
    set(${result} "" PARENT_SCOPE)
    if(MSVC)
        return() # The runtime uses Windows Interlocked intrinsics here.
    endif()
    cmake_push_check_state(RESET)
    # The compiler driver may already provide atomic helpers with -pthread.
    set(CMAKE_REQUIRED_LIBRARIES ${ARGN})
    # Cross toolchains may normally skip the linker for try_compile().
    set(CMAKE_TRY_COMPILE_TARGET_TYPE EXECUTABLE)
    if(CMAKE_BUILD_TYPE AND NOT CMAKE_TRY_COMPILE_CONFIGURATION)
        set(CMAKE_TRY_COMPILE_CONFIGURATION "${CMAKE_BUILD_TYPE}")
    endif()
    if(APPLE)
        set(CMAKE_REQUIRED_INCLUDES "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/../core/intrinsics")
    endif()
    set(probe [=[
        #include <cstdint>
        template<class T> T update(volatile T* slot, T value) {
            T old = 0;
            __atomic_compare_exchange_n(slot, &old, value, false, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
            old ^= __atomic_exchange_n(slot, value, __ATOMIC_SEQ_CST);
            old ^= __atomic_fetch_or(slot, value, __ATOMIC_SEQ_CST);
            old ^= __atomic_fetch_and(slot, value, __ATOMIC_SEQ_CST);
            return old;
        }
        template<class T> T counter(volatile T* slot, T value) {
            __atomic_store_n(slot, value, __ATOMIC_SEQ_CST);
            T old = __atomic_load_n(slot, __ATOMIC_SEQ_CST);
            old ^= __atomic_add_fetch(slot, value, __ATOMIC_SEQ_CST);
            return old ^ update(slot, value);
        }
        volatile std::uint8_t a;
        volatile std::uint16_t b;
        volatile std::uint32_t c;
        #if defined(__APPLE__) && defined(__ARM_ARCH_6K__)
        // Exercise the actual pthread fallback instead of requiring libatomic.
        #include "dn2cpp_apple_armv6_atomics.inc"
        std::int64_t d;
        #else
        volatile std::uint64_t d;
        #endif
        int main(int argc, char**) {
            auto small = update(&a, std::uint8_t(argc)) ^ update(&b, std::uint16_t(argc)) ^
                counter(&c, std::uint32_t(argc));
            #if defined(__APPLE__) && defined(__ARM_ARCH_6K__)
            return static_cast<int>(small ^ dn2cpp_atomic_add_i8(&d, argc));
            #else
            return static_cast<int>(small ^ counter(&d, std::uint64_t(argc)));
            #endif
        }
    ]=])
    # Recheck if the build directory is reconfigured with different ISA flags.
    unset(DN2CPP_ATOMICS_LINK_DIRECT CACHE)
    unset(DN2CPP_ATOMICS_LINK_WITH_LIBRARY CACHE)
    check_cxx_source_compiles("${probe}" DN2CPP_ATOMICS_LINK_DIRECT)
    if(NOT DN2CPP_ATOMICS_LINK_DIRECT)
        list(APPEND CMAKE_REQUIRED_LIBRARIES atomic)
        check_cxx_source_compiles("${probe}" DN2CPP_ATOMICS_LINK_WITH_LIBRARY)
        if(DN2CPP_ATOMICS_LINK_WITH_LIBRARY)
            set(${result} atomic PARENT_SCOPE)
        elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux")
            message(FATAL_ERROR "Cannot link 8, 16, 32 and 64-bit atomic operations directly or with libatomic. Check the target compiler, flags and sysroot.")
        endif()
    endif()
    cmake_pop_check_state()
endfunction()
