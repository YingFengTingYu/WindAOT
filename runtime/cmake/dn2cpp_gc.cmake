# The source build and both runtime import paths must agree on the collector.
option(DN2CPP_USE_GC "Compile and link the vendored Boehm-Demers-Weiser GC" ON)
option(DN2CPP_GC_INCREMENTAL_DEFAULT "Default the .NET-module app to incremental GC" ON)
# CMake 3.20 may discard an embedding project's normal variable when the
# cache entry is first created. Seed the cache from the caller's selection.
if(NOT DEFINED DN2CPP_GC_BACKEND)
    set(DN2CPP_GC_BACKEND unity)
endif()
set(DN2CPP_GC_BACKEND "${DN2CPP_GC_BACKEND}" CACHE STRING "Boehm GC source tree (upstream is for development)")
set_property(CACHE DN2CPP_GC_BACKEND PROPERTY STRINGS unity upstream)
if(NOT DN2CPP_GC_BACKEND MATCHES "^(unity|upstream)$")
    message(FATAL_ERROR "Unknown DN2CPP_GC_BACKEND='${DN2CPP_GC_BACKEND}'. Use unity or upstream.")
endif()
if(DN2CPP_JAVA_MARSHAL AND NOT DN2CPP_USE_GC)
    message(FATAL_ERROR "Java reference tracking requires the GC.")
endif()
if(DN2CPP_USE_GC AND DN2CPP_GC_BACKEND STREQUAL "upstream")
    if(CMAKE_SYSTEM_NAME STREQUAL "watchOS")
        message(FATAL_ERROR "watchOS requires DN2CPP_GC_BACKEND=unity for pthread suspension.")
    elseif(WIND_WINDOWS_MODEL AND NOT WIND_WINDOWS_MODEL STREQUAL "uwp")
        message(FATAL_ERROR "Windows 8.x packages require DN2CPP_GC_BACKEND=unity for cooperative suspension.")
    endif()
endif()

function(dn2cpp_check_gc_import)
    set(hint "Build a matching runtime or omit DN2CPP_RUNTIME_EXPORT.")
    get_property(defs TARGET dn2cpp::dn2cpp_runtime PROPERTY INTERFACE_COMPILE_DEFINITIONS)
    if((DN2CPP_USE_GC AND NOT "DN2CPP_USE_BOEHM_GC" IN_LIST defs)
       OR (NOT DN2CPP_USE_GC AND "DN2CPP_USE_BOEHM_GC" IN_LIST defs))
        message(FATAL_ERROR "Imported runtime has a different DN2CPP_USE_GC. ${hint}")
    endif()
    if(NOT DN2CPP_USE_GC)
        return()
    endif()
    if(NOT TARGET dn2cpp::dn2cpp_gc)
        message(FATAL_ERROR "Imported runtime lacks its dn2cpp_gc target. ${hint}")
    endif()
    get_property(backend TARGET dn2cpp::dn2cpp_gc PROPERTY DN2CPP_GC_BACKEND)
    if("${backend}" STREQUAL "")
        # Legacy exports carry the collector's public gc.h include directory.
        # Compare only its suffix so that moving the runtime tree still works.
        get_property(dirs TARGET dn2cpp::dn2cpp_gc PROPERTY INTERFACE_INCLUDE_DIRECTORIES)
        foreach(dir IN LISTS dirs)
            if(dir MATCHES "/bdwgc-upstream/include/?$")
                list(APPEND backend upstream)
            elseif(dir MATCHES "/bdwgc/include/?$")
                list(APPEND backend unity)
            endif()
        endforeach()
        list(REMOVE_DUPLICATES backend)
    endif()
    if(NOT backend STREQUAL DN2CPP_GC_BACKEND)
        message(FATAL_ERROR "Imported runtime has DN2CPP_GC_BACKEND='${backend}', expected '${DN2CPP_GC_BACKEND}'. ${hint}")
    endif()
endfunction()

# enable_language(ASM) must run at directory scope for SPARC.
macro(dn2cpp_add_gc)
    if(DN2CPP_GC_BACKEND STREQUAL "upstream")
        set(_dn2cpp_gc_root "${DN2CPP_ROOT}/third_party/bdwgc-upstream")
    else()
        set(_dn2cpp_gc_root "${DN2CPP_ROOT}/third_party/bdwgc")
    endif()
    if(NOT EXISTS "${_dn2cpp_gc_root}/extra/gc.c" OR NOT EXISTS "${_dn2cpp_gc_root}/include/gc.h")
        message(FATAL_ERROR "Missing DN2CPP_GC_BACKEND=${DN2CPP_GC_BACKEND} sources in ${_dn2cpp_gc_root}.")
    endif()
    add_library(dn2cpp_gc STATIC "${_dn2cpp_gc_root}/extra/gc.c")
    _dn2cpp_compile_options_silent(dn2cpp_gc)
    set_property(TARGET dn2cpp_gc PROPERTY DN2CPP_GC_BACKEND "${DN2CPP_GC_BACKEND}")
    set_property(TARGET dn2cpp_gc APPEND PROPERTY EXPORT_PROPERTIES DN2CPP_GC_BACKEND)
    target_include_directories(dn2cpp_gc PUBLIC "${_dn2cpp_gc_root}/include")
    target_compile_definitions(dn2cpp_gc PRIVATE GC_BUILTIN_ATOMIC NO_EXECUTE_PERMISSION)

    if(EMSCRIPTEN)
        # Single-threaded stack scanning. No mprotect VDB. _GNU_SOURCE exposes
        # the sbrk declaration needed by os_dep.c in Emscripten's unistd.h.
        target_compile_definitions(dn2cpp_gc PUBLIC GC_DISABLE_INCREMENTAL PRIVATE _GNU_SOURCE)
    else()
        # Every consumer of gc.h must see the same thread API as the collector.
        target_compile_definitions(dn2cpp_gc PUBLIC GC_THREADS)
    endif()
    if(WIN32)
        # The collector is static even when the CRT is dynamic (_DLL).
        target_compile_definitions(dn2cpp_gc PUBLIC GC_NOT_DLL)
        if(WIND_WINDOWS_MODEL AND NOT WIND_WINDOWS_MODEL STREQUAL "uwp")
            # Scan the main image and registered stacks without DLL walks or
            # SEH during marking. Windows ARM32 Clang cannot compile __try.
            target_compile_definitions(dn2cpp_gc PUBLIC GC_WIND_COOPERATIVE GC_DISABLE_INCREMENTAL GC_NO_THREAD_REDIRECTS
                PRIVATE GC_NO_THREADS_DISCOVERY NO_WRAP_MARK_SOME)
        endif()
    elseif(CMAKE_SYSTEM_NAME STREQUAL "watchOS")
        # Mach thread suspension is unavailable, including on simulators.
        target_compile_definitions(dn2cpp_gc PUBLIC GC_WIND_WATCHOS
            PRIVATE SIG_SUSPEND=SIGUSR1 SIG_THR_RESTART=SIGUSR2 GC_EXPLICIT_SIGNALS_UNBLOCK)
    elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux")
        if(DN2CPP_LINUX_LIBC STREQUAL "musl")
            # __environ lives in musl, so find DATASTART in the ELF image.
            target_compile_definitions(dn2cpp_gc PRIVATE GC_WIND_MUSL)
        elseif(DN2CPP_LINUX_LIBC STREQUAL "bionic")
            # Share Bionic's pthread and loader ABI without enabling JNI.
            target_compile_definitions(dn2cpp_gc PUBLIC HOST_ANDROID=1)
        endif()
        # Probe the actual compiler. Toolchains may use CPU aliases.
        include(CheckCSourceCompiles)
        check_c_source_compiles("#if !defined(__sparc__) && !defined(sparc)\n#error not SPARC\n#endif\nint main(void){return 0;}" DN2CPP_GC_SPARC)
        if(DN2CPP_GC_SPARC)
            enable_language(ASM)
            target_sources(dn2cpp_gc PRIVATE "${_dn2cpp_gc_root}/sparc_mach_dep.S")
        endif()
    endif()

    if(DN2CPP_GC_BACKEND STREQUAL "upstream")
        # Use the emitted write barriers as the dirty-bit source. Unity
        # already sets MANUAL_VDB in its private gcconfig.h.
        target_compile_definitions(dn2cpp_gc PRIVATE MANUAL_VDB)
    elseif(NOT EMSCRIPTEN)
        # With thread-local lists Unity counts requested bytes itself.
        # Make this public so the runtime does not double-count them.
        target_compile_definitions(dn2cpp_gc PUBLIC THREAD_LOCAL_ALLOC PRIVATE USE_SPIN_LOCK)
        if(_dn2cpp_win32_dll_tls)
            target_compile_definitions(dn2cpp_gc PRIVATE USE_WIN32_SPECIFIC)
        elseif(APPLE AND NOT DN2CPP_HAS_APPLE_THREAD_LOCAL)
            target_compile_definitions(dn2cpp_gc PRIVATE USE_PTHREAD_SPECIFIC)
        elseif(NOT WIN32)
            # Pthread key destructors may outlive an unloaded library.
            target_compile_definitions(dn2cpp_gc PRIVATE USE_COMPILER_TLS)
        endif()
        if(CMAKE_SYSTEM_NAME STREQUAL "Windows" AND NOT WINDOWS_STORE AND NOT WIND_WINDOWS_MODEL)
            # gc_tiny_fl.h also checks the compiler target and block size.
            target_compile_definitions(dn2cpp_gc PUBLIC DN2CPP_GC_MEDIUM_LISTS)
        elseif(ANDROID)
            # r16b's unified link.h declares link_map and r_debug at every API.
            if(ANDROID_PLATFORM_LEVEL LESS 21)
                target_compile_definitions(dn2cpp_gc PRIVATE GC_DONT_DEFINE_LINK_MAP)
                if(CMAKE_ANDROID_ARCH_ABI MATCHES "^armeabi")
                    # The runtime unmasks these signals before GC_INIT.
                    target_compile_definitions(dn2cpp_gc PRIVATE NO_SIGNALS_UNBLOCK_IN_MAIN)
                endif()
            endif()
            if(CMAKE_ANDROID_ARCH_ABI STREQUAL "mips64")
                # r16b's MIPS64 Bionic setjmp and unified jmp_buf disagree.
                target_compile_definitions(dn2cpp_gc PRIVATE HAVE_BUILTIN_UNWIND_INIT)
            endif()
        endif()
    endif()
endmacro()
