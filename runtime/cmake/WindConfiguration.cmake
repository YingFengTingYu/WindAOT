# Include before project(). Some toolchains otherwise initialize the cache
# to Debug. Explicit command-line, environment and embedding choices win.
include_guard(GLOBAL)
get_property(_wind_multi GLOBAL PROPERTY GENERATOR_IS_MULTI_CONFIG)
if(_wind_multi)
    if(NOT DEFINED CMAKE_CONFIGURATION_TYPES AND "$ENV{CMAKE_CONFIGURATION_TYPES}" STREQUAL "")
        set(CMAKE_CONFIGURATION_TYPES "Release;Debug;RelWithDebInfo;MinSizeRel" CACHE STRING "Build configurations")
    endif()
elseif(NOT CMAKE_BUILD_TYPE AND "$ENV{CMAKE_BUILD_TYPE}" STREQUAL "")
    set(CMAKE_BUILD_TYPE Release CACHE STRING "Build configuration" FORCE)
    set_property(CACHE CMAKE_BUILD_TYPE PROPERTY STRINGS Release Debug RelWithDebInfo MinSizeRel)
endif()
unset(_wind_multi)

# CMake treats an arbitrary non-empty variable (including a typo) as true.
# Only accept documented boolean spellings for exported switches.
function(wind_bool name out)
    string(TOUPPER "${${name}}" value)
    if(value MATCHES "^(ON|TRUE|YES|Y|1)$")
        set(${out} ON PARENT_SCOPE)
    elseif(value MATCHES "^(OFF|FALSE|NO|N|0)$")
        set(${out} OFF PARENT_SCOPE)
    else()
        message(FATAL_ERROR "Invalid ${name}='${${name}}'. Use ON or OFF.")
    endif()
endfunction()

# Keep export decisions out of the user cache. A re-export may change them,
# but an explicit, conflicting -D must never silently change the native ABI.
function(wind_export_bool name expected reason)
    if(DEFINED ${name})
        wind_bool(${name} configured)
        if(NOT configured STREQUAL expected)
            message(FATAL_ERROR "${name} conflicts with the export (${expected}). ${reason}")
        endif()
    endif()
    set(${name} "${expected}" PARENT_SCOPE)
endfunction()

# Keep the user's request separate from this configure's effective value.
# AUTO can change when the application's imports or native host change.
function(wind_optional_library library default)
    set(name DN2CPP_USE_${library})
    if(NOT DEFINED ${name})
        set(${name} AUTO CACHE STRING "Build ${library} when required by this app")
        set_property(CACHE ${name} PROPERTY STRINGS AUTO ON OFF)
    endif()
    string(TOUPPER "${${name}}" request)
    if(request STREQUAL "AUTO")
        set(enabled "${default}")
    else()
        wind_bool(${name} enabled)
    endif()
    set(_requested_${library} "${request}" PARENT_SCOPE)
    set(${name} "${enabled}" PARENT_SCOPE)
endfunction()
