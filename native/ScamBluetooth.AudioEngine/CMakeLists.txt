cmake_minimum_required(VERSION 3.24)
project(ScamBluetooth.AudioEngine LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(scam_audio_core STATIC
    src/audio_converter.cpp
    src/latency_tracker.cpp
)
target_include_directories(scam_audio_core PUBLIC
    ${CMAKE_CURRENT_SOURCE_DIR}/include
)

if(WIN32)
    add_library(ScamBluetooth.AudioEngine SHARED
        src/wasapi_device_enumerator.cpp
        src/process_loopback_capture.cpp
        src/a2dp_session_resolver.cpp
        src/wasapi_audio_router.cpp
        src/engine_exports.cpp
    )
    target_compile_definitions(ScamBluetooth.AudioEngine PRIVATE
        SCAM_ENGINE_EXPORTS
        UNICODE
        _UNICODE
        NOMINMAX
        WIN32_LEAN_AND_MEAN
    )
    target_link_libraries(ScamBluetooth.AudioEngine PRIVATE
        scam_audio_core
        ole32
        oleaut32
        avrt
        mmdevapi
        propsys
        ksuser
        uuid
    )
endif()
