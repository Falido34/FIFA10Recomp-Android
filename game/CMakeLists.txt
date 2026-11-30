# fifa10 - ReXGlue Recompiled Project
#
# SDK boilerplate lives in generated/rexglue.cmake.

cmake_minimum_required(VERSION 3.25)
project(fifa10 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

include(generated/rexglue.cmake)

# The release version (VERSION at the repository root) for the executables' version information.
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/../VERSION")
file(STRINGS "${CMAKE_CURRENT_SOURCE_DIR}/../VERSION" FIFA10_VERSION LIMIT_COUNT 1)
string(STRIP "${FIFA10_VERSION}" FIFA10_VERSION)
string(REPLACE "." ";" _fifa10_v "${FIFA10_VERSION}.0.0")
list(GET _fifa10_v 0 FIFA10_VERSION_MAJOR)
list(GET _fifa10_v 1 FIFA10_VERSION_MINOR)
list(GET _fifa10_v 2 FIFA10_VERSION_PATCH)
configure_file(res/version.h.in "${CMAKE_BINARY_DIR}/fifa10_version.h" @ONLY)

# Sources
set(FIFA10_SOURCES
    src/main.cpp
    src/host_math.cpp
)

if(WIN32)
    # res/*.rc: version information (res/version_info.rc). The exe's icon is cut from your disc's dashboard
    # art (python mods/make_icons.py "<disc folder>"): without it, fifa10.exe has the default icon.
    add_executable(fifa10 WIN32 ${FIFA10_SOURCES} res/fifa10.rc)
    # (the generated fifa10_version.h, for the .rc files only: the C++ flags stay untouched)
    set_source_files_properties(res/fifa10.rc res/fifadllzf.rc PROPERTIES INCLUDE_DIRECTORIES "${CMAKE_BINARY_DIR}")
    if(EXISTS "${CMAKE_CURRENT_SOURCE_DIR}/res/fifa10.ico")
        set_source_files_properties(res/fifa10.rc PROPERTIES COMPILE_DEFINITIONS FIFA10_ICON)
    endif()
else()
    add_executable(fifa10 ${FIFA10_SOURCES})
endif()

rexglue_setup_target(fifa10 GPU_PLUGINS xenos)

# ReGPU renderer as a second GPU plugin (--gpu_plugin=regpu): the launcher's default; the SDK's xenos
# ("Classic") stays selectable in PC SETTINGS.
option(FIFA10_REGPU_PLUGIN "Build rexgpu-regpu.dll (ReGPU, Direct3D 12)" ON)
if(FIFA10_REGPU_PLUGIN AND WIN32)
    add_subdirectory(regpu-plugin)
endif()

# Guest module (fifadllzf.xex) needs a few host symbols the SDK does not ship.
if(TARGET fifa10_fifadllzf)
    target_sources(fifa10_fifadllzf PRIVATE src/platform_stubs.cpp src/host_math.cpp src/probes.cpp src/settings_tab.cpp
                   src/disc_compat.cpp)   # (European discs: see the file)
    if(WIN32)
        target_sources(fifa10_fifadllzf PRIVATE res/fifadllzf.rc)
    endif()
    # PDB and MSVC forced-include flags are Windows-only. Android/Clang uses -include.
    if(WIN32)
        target_link_options(fifa10_fifadllzf PRIVATE /DEBUG)
        target_compile_options(fifa10_fifadllzf PRIVATE "SHELL:/FI ${CMAKE_CURRENT_SOURCE_DIR}/src/game_hooks.h")
    else()
        target_compile_options(fifa10_fifadllzf PRIVATE
            "SHELL:-include ${CMAKE_CURRENT_SOURCE_DIR}/src/game_hooks.h")
    endif()
endif()
