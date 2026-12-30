# The linker produces a normal executable or shared object. Process that
# file before deployment checks, signing or packaging. No input archive,
# imported library or staged SDK pack is modified.
if(CMAKE_SCRIPT_MODE_FILE)
    if(configuration MATCHES "^[Dd][Ee][Bb][Uu][Gg]$")
        return()
    endif()
    if(mode STREQUAL "separate")
        file(MAKE_DIRECTORY "${symbols}")
        get_filename_component(name "${binary}" NAME)
        set(debugfile "${symbols}/${name}.dbg")
        execute_process(COMMAND "${objcopy}" --only-keep-debug "${binary}" "${debugfile}"
            COMMAND_ERROR_IS_FATAL ANY)
    endif()
    execute_process(COMMAND "${strip}" --strip-unneeded "${binary}"
        COMMAND_ERROR_IS_FATAL ANY)
    if(mode STREQUAL "separate")
        execute_process(COMMAND "${objcopy}" "--add-gnu-debuglink=${debugfile}" "${binary}"
            COMMAND_ERROR_IS_FATAL ANY)
    endif()
    return()
endif()

# Preserve the old DN2CPP_STRIP switch for existing native build scripts.
set(WINDAOT_SYMBOLS "" CACHE STRING "Release native symbols (strip, keep or separate)")
set_property(CACHE WINDAOT_SYMBOLS PROPERTY STRINGS strip keep separate)
if("${WINDAOT_SYMBOLS}" STREQUAL "")
    if(DN2CPP_STRIP)
        set(WINDAOT_SYMBOLS strip)
    else()
        set(WINDAOT_SYMBOLS keep)
    endif()
endif()
if(NOT WINDAOT_SYMBOLS MATCHES "^(strip|keep|separate)$")
    message(FATAL_ERROR "WINDAOT_SYMBOLS must be strip, keep or separate.")
endif()
if(NOT WINDAOT_SYMBOLS STREQUAL "strip")
    if(MSVC)
        add_compile_options("$<$<NOT:$<CONFIG:Debug>>:/Zi>")
    elseif(ANDROID OR CMAKE_SYSTEM_NAME STREQUAL "Linux")
        add_compile_options(-g)
    elseif(WINDAOT_SYMBOLS STREQUAL "separate")
        message(FATAL_ERROR "Separate symbols require Linux, Android or MSVC.")
    endif()
endif()

function(windaot_finalize_symbols target)
    if(MSVC)
        # Keep all PDBs outside bin, including explicitly requested Debug.
        set_target_properties(${target} PROPERTIES
            PDB_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/symbols/$<CONFIG>")
        if(NOT WINDAOT_SYMBOLS STREQUAL "strip")
            target_link_options(${target} PRIVATE "$<$<NOT:$<CONFIG:Debug>>:/DEBUG:FULL>")
        endif()
    elseif((ANDROID OR CMAKE_SYSTEM_NAME STREQUAL "Linux") AND NOT WINDAOT_SYMBOLS STREQUAL "keep")
        if(NOT CMAKE_STRIP OR (WINDAOT_SYMBOLS STREQUAL "separate" AND NOT CMAKE_OBJCOPY))
            message(FATAL_ERROR "The target toolchain must provide strip and, for separate symbols, objcopy.")
        endif()
        get_property(multi GLOBAL PROPERTY GENERATOR_IS_MULTI_CONFIG)
        set(symbols "${CMAKE_BINARY_DIR}/symbols")
        if(multi)
            string(APPEND symbols "/$<CONFIG>")
        endif()
        if(WINDAOT_SYMBOLS STREQUAL "separate")
            set_property(TARGET ${target} APPEND PROPERTY ADDITIONAL_CLEAN_FILES
                "${symbols}/$<TARGET_FILE_NAME:${target}>.dbg")
        endif()
        set_property(TARGET ${target} APPEND PROPERTY LINK_DEPENDS "${CMAKE_CURRENT_FUNCTION_LIST_FILE}")
        add_custom_command(TARGET ${target} POST_BUILD
            COMMAND "${CMAKE_COMMAND}" "-Dconfiguration=$<CONFIG>" "-Dmode=${WINDAOT_SYMBOLS}"
                "-Dstrip=${CMAKE_STRIP}" "-Dobjcopy=${CMAKE_OBJCOPY}"
                "-Dbinary=$<TARGET_FILE:${target}>" "-Dsymbols=${symbols}"
                -P "${CMAKE_CURRENT_FUNCTION_LIST_FILE}"
            VERBATIM)
    endif()
endfunction()
