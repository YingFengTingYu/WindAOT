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
