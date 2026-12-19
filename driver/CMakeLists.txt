cmake_minimum_required(VERSION 3.24)

cmake_policy(SET CMP0091 NEW)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

project(OVR_TrackingOffset_Driver LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

set(OTO_DRIVER_NAME OVR-TrackingOffset)

include(FetchContent)

set(OTO_DEPS_DIR ${CMAKE_BINARY_DIR}/_deps_headers)

set(OPENVR_TAG v2.18.4)
set(OPENVR_DRIVER_H ${OTO_DEPS_DIR}/openvr/openvr_driver.h)
if(NOT EXISTS ${OPENVR_DRIVER_H})
    file(DOWNLOAD
        https://raw.githubusercontent.com/ValveSoftware/openvr/${OPENVR_TAG}/headers/openvr_driver.h
        ${OPENVR_DRIVER_H}
        EXPECTED_HASH SHA256=58b08c7e8e6836605c2bdb2b02459d43b6fe5d9db0c8664ae78d697e8d17a17e
        TLS_VERIFY ON)
endif()

set(NLOHMANN_JSON_TAG v3.12.0)
set(NLOHMANN_JSON_H ${OTO_DEPS_DIR}/nlohmann/nlohmann/json.hpp)
if(NOT EXISTS ${NLOHMANN_JSON_H})
    file(DOWNLOAD
        https://raw.githubusercontent.com/nlohmann/json/${NLOHMANN_JSON_TAG}/single_include/nlohmann/json.hpp
        ${NLOHMANN_JSON_H}
        EXPECTED_HASH SHA256=aaf127c04cb31c406e5b04a63f1ae89369fccde6d8fa7cdda1ed4f32dfc5de63
        TLS_VERIFY ON)
endif()

FetchContent_Declare(minhook
    GIT_REPOSITORY https://github.com/TsudaKageyu/minhook.git
    GIT_TAG c3fcafdc10146beb5919319d0683e44e3c30d537 # v1.3.4
)
FetchContent_MakeAvailable(minhook)

add_library(driver_${OTO_DRIVER_NAME} SHARED
    src/main.cpp
    src/driver.cpp
    src/hooks.cpp
    src/offset_store.cpp
    src/config.cpp
    src/pipe_server.cpp
    src/log.cpp
    src/util.cpp
)

target_include_directories(driver_${OTO_DRIVER_NAME} SYSTEM PRIVATE
    ${OTO_DEPS_DIR}/openvr
    ${OTO_DEPS_DIR}/nlohmann
)

target_compile_definitions(driver_${OTO_DRIVER_NAME} PRIVATE
    WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE
)

if(MSVC)
    target_compile_options(driver_${OTO_DRIVER_NAME} PRIVATE /utf-8 /W4 /permissive- /EHsc /external:W0 /external:anglebrackets)
endif()

target_link_libraries(driver_${OTO_DRIVER_NAME} PRIVATE minhook shell32 ole32)

set(OTO_LAYOUT_DIR ${CMAKE_BINARY_DIR}/${OTO_DRIVER_NAME})
set(OTO_GENERATED_DIR ${CMAKE_BINARY_DIR}/generated)
configure_file(resources/driver.vrdrivermanifest.in ${OTO_GENERATED_DIR}/driver.vrdrivermanifest @ONLY)
configure_file(resources/settings/default.vrsettings.in ${OTO_GENERATED_DIR}/default.vrsettings @ONLY)

add_custom_command(TARGET driver_${OTO_DRIVER_NAME} POST_BUILD
    COMMAND ${CMAKE_COMMAND} -E make_directory ${OTO_LAYOUT_DIR}/bin/win64
    COMMAND ${CMAKE_COMMAND} -E make_directory ${OTO_LAYOUT_DIR}/resources/settings
    COMMAND ${CMAKE_COMMAND} -E copy_if_different
            ${OTO_GENERATED_DIR}/driver.vrdrivermanifest ${OTO_LAYOUT_DIR}/
    COMMAND ${CMAKE_COMMAND} -E copy_if_different
            ${OTO_GENERATED_DIR}/default.vrsettings ${OTO_LAYOUT_DIR}/resources/settings/
    COMMAND ${CMAKE_COMMAND} -E copy_if_different
            $<TARGET_FILE:driver_${OTO_DRIVER_NAME}> ${OTO_LAYOUT_DIR}/bin/win64/
    COMMENT "Assembling SteamVR driver folder in ${OTO_LAYOUT_DIR}"
)
