# Minimal configuration for the pinned minipal and LibsNative CMakeLists.
# Keep the real CMake system name, compiler, target and sysroot throughout.
if(NOT WINDAOT_TRIPLE OR NOT CMAKE_SIZEOF_VOID_P)
    message(FATAL_ERROR "Missing Apple target triple or C compiler ABI.")
endif()
set(CMAKE_C_STANDARD 11)
set(CMAKE_TRY_COMPILE_CONFIGURATION Release)
set(CMAKE_REQUIRED_FLAGS "${CMAKE_REQUIRED_FLAGS} -Werror=unguarded-availability")
set(CLR_CMAKE_HOST_UNIX ON)
set(CLR_CMAKE_TARGET_UNIX ON)
set(CLR_CMAKE_HOST_APPLE ON)
set(CLR_CMAKE_TARGET_APPLE ON)
set(CLR_CMAKE_TARGET_APPLE_MOBILE ON)
set(CLR_CMAKE_USE_SYSTEM_ZLIB ON)

# Select the mobile source lists (hybrid ICU, keychain, no fork/sendfile).
# The upstream tvOS list also omits GSS.framework, unavailable on watchOS.
# These are .NET source guards. Swift must receive the actual target triple
# instead of deriving an iOS or tvOS triple from the source list.
if(CMAKE_SYSTEM_NAME STREQUAL "visionOS")
    set(CLR_CMAKE_TARGET_IOS ON)
    add_compile_definitions(TARGET_VISIONOS TARGET_IOS)
else()
    set(CLR_CMAKE_TARGET_TVOS ON)
    add_compile_definitions(TARGET_WATCHOS TARGET_TVOS)
endif()
set(SWIFT_COMPILER_TARGET "${WINDAOT_TRIPLE}")
set(SWIFT_OPTIMIZATION_FLAG "-O")

add_compile_definitions(HOST_UNIX TARGET_UNIX HOST_APPLE TARGET_APPLE)
if(CMAKE_OSX_ARCHITECTURES STREQUAL "x86_64")
    add_compile_definitions(HOST_AMD64 TARGET_AMD64)
elseif(CMAKE_OSX_ARCHITECTURES MATCHES "^arm64(_32)?$")
    add_compile_definitions(HOST_ARM64 TARGET_ARM64)
else()
    message(FATAL_ERROR "Unsupported full mobile PAL CPU: ${CMAKE_OSX_ARCHITECTURES}")
endif()
# Apple Watch arm64_32 executes AArch64 instructions using 32-bit pointers.
if(CMAKE_OSX_ARCHITECTURES STREQUAL "arm64_32")
    if(NOT CMAKE_SIZEOF_VOID_P EQUAL 4)
        message(FATAL_ERROR "arm64_32 requires an ILP32 compiler.")
    endif()
elseif(CMAKE_SIZEOF_VOID_P EQUAL 8)
    add_compile_definitions(HOST_64BIT TARGET_64BIT)
else()
    message(FATAL_ERROR "Expected a 64-bit mobile ABI.")
endif()

# Keep the upstream C compiler policy for the selected sources. The library
# project uses -Weverything and normally inherits these flags from CoreCLR.
add_compile_options(-fvisibility=hidden -fstack-protector-strong -ffp-contract=off
    -Wno-unknown-warning-option -Wno-reserved-identifier -Wno-unsafe-buffer-usage
    -Wno-cast-function-type-strict -Wno-switch-default -Wno-unused-variable
    -Wno-unused-function -Wno-unused-but-set-variable)
