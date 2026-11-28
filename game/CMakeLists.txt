# fifa10 - ReXGlue Recompiled Project
#
# SDK boilerplate lives in generated/rexglue.cmake.

cmake_minimum_required(VERSION 3.25)
project(fifa10 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

include(generated/rexglue.cmake)

# Sources
set(FIFA10_SOURCES
    src/main.cpp
    src/host_math.cpp
)

if(WIN32)
    # The exe's icon is cut from your disc's dashboard art (python mods/make_icons.py "<disc folder>"):
    # without it, fifa10.exe has the default icon.
    if(EXISTS "${CMAKE_CURRENT_SOURCE_DIR}/res/fifa10.ico")
        add_executable(fifa10 WIN32 ${FIFA10_SOURCES} res/fifa10.rc)
    else()
        add_executable(fifa10 WIN32 ${FIFA10_SOURCES})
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
    target_sources(fifa10_fifadllzf PRIVATE src/platform_stubs.cpp src/host_math.cpp src/probes.cpp src/settings_tab.cpp)
    # PDB so crash_trace.h can name the generated sub_XXXXXXXX functions in a host stack.
    target_link_options(fifa10_fifadllzf PRIVATE /DEBUG)
    target_compile_options(fifa10_fifadllzf PRIVATE "SHELL:/FI ${CMAKE_CURRENT_SOURCE_DIR}/src/game_hooks.h")
endif()
