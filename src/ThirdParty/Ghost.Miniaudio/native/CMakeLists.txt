cmake_minimum_required(VERSION 3.20)
project(miniaudio LANGUAGES C)

set(MINIAUDIO_SOURCE_DIR "" CACHE PATH "Directory containing miniaudio.h")

if(NOT EXISTS "${MINIAUDIO_SOURCE_DIR}/miniaudio.h")
    message(FATAL_ERROR "MINIAUDIO_SOURCE_DIR must contain miniaudio.h")
endif()

set(STB_VORBIS_DIR "${MINIAUDIO_SOURCE_DIR}/extras")
if(NOT EXISTS "${STB_VORBIS_DIR}/stb_vorbis.c")
    message(FATAL_ERROR "miniaudio extras/stb_vorbis.c not found under '${STB_VORBIS_DIR}'")
endif()

add_library(miniaudio SHARED
    ghost_miniaudio.c
)

set_target_properties(miniaudio PROPERTIES
    C_STANDARD 11
    C_STANDARD_REQUIRED ON
    OUTPUT_NAME "miniaudio"
)

target_include_directories(miniaudio PRIVATE
    "${CMAKE_CURRENT_SOURCE_DIR}"
    "${MINIAUDIO_SOURCE_DIR}"
    "${STB_VORBIS_DIR}"
)

target_compile_definitions(miniaudio PRIVATE
    GHOST_MINIAUDIO_BUILD_DLL
)

if(WIN32)
    target_compile_definitions(miniaudio PRIVATE _CRT_SECURE_NO_WARNINGS)
else()
    target_link_libraries(miniaudio PRIVATE m pthread dl)
endif()
