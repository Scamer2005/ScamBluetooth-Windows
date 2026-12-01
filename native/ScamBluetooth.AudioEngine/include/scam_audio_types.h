#pragma once

#include <cstdint>

#ifdef _WIN32
  #ifdef SCAM_ENGINE_EXPORTS
    #define SCAM_API __declspec(dllexport)
  #else
    #define SCAM_API __declspec(dllimport)
  #endif
  #define SCAM_CALL __cdecl
#else
  #define SCAM_API
  #define SCAM_CALL
#endif

extern "C" {

enum ScamRoutingMode : int32_t {
    SCAM_MODE_BT_TO_PHYSICAL = 0,
    SCAM_MODE_BT_TO_BT       = 1,
    SCAM_MODE_PHYSICAL_TO_BT = 2
};

enum ScamStreamState : int32_t {
    SCAM_STATE_STOPPED      = 0,
    SCAM_STATE_STARTING     = 1,
    SCAM_STATE_RUNNING      = 2,
    SCAM_STATE_RECOVERING   = 3,
    SCAM_STATE_ERROR        = 4
};

enum ScamEndpointDirection : int32_t {
    SCAM_DIR_CAPTURE = 0,
    SCAM_DIR_RENDER  = 1
};

enum ScamTransportKind : int32_t {
    SCAM_TRANSPORT_PHYSICAL            = 0,
    SCAM_TRANSPORT_BLUETOOTH_A2DP      = 1,
    SCAM_TRANSPORT_BLUETOOTH_HFP       = 2,
    SCAM_TRANSPORT_VIRTUAL_SCAM_INPUT  = 3,
    SCAM_TRANSPORT_VIRTUAL_SCAM_OUTPUT = 4,
    SCAM_TRANSPORT_A2DP_SINK_LOOPBACK  = 5
};

enum ScamCaptureModeKind : int32_t {
    SCAM_CAPTURE_DIRECT_ENDPOINT    = 0,
    SCAM_CAPTURE_PROCESS_LOOPBACK   = 1,
    SCAM_CAPTURE_ENDPOINT_LOOPBACK  = 2,
    SCAM_CAPTURE_PASSTHROUGH_MON    = 3
};

struct ScamEngineConfig {
    int32_t  mode;
    wchar_t  inputDeviceId[256];
    wchar_t  outputDeviceId[256];
    uint32_t useProcessLoopback;
    uint32_t targetLoopbackPid;
    uint32_t preferredSampleRate;
    uint32_t bufferFrames;
    uint32_t preferExclusiveMode;
    int32_t  inputTransportKind;
    int32_t  outputTransportKind;
    uint32_t passthroughMonitorOnly;
    wchar_t  a2dpSourceHint[128];
    wchar_t  loopbackFallbackEndpointId[256];
};

struct ScamEngineTelemetry {
    int32_t  state;
    int32_t  lastErrorCode;
    uint32_t inputSampleRate;
    uint32_t outputSampleRate;
    uint16_t inputChannels;
    uint16_t outputChannels;
    uint32_t effectiveBufferFrames;
    uint32_t resamplingActive;
    uint32_t exclusiveModeActive;
    float    measuredEngineLatencyMs;
    float    measuredBufferLatencyMs;
    float    estimatedBluetoothLatencyMs;
    float    inputPeakLeft;
    float    inputPeakRight;
    float    outputPeakLeft;
    float    outputPeakRight;
    uint64_t framesProcessed;
    uint64_t underrunCount;
    uint64_t overrunCount;
    wchar_t  statusMessage[256];
    int32_t  captureModeKind;
    wchar_t  activeSessionInfo[128];
};

struct ScamEndpointInfoC {
    wchar_t  id[256];
    wchar_t  friendlyName[256];
    int32_t  direction;
    int32_t  transportKind;
    uint32_t defaultSampleRate;
    uint16_t channels;
    uint8_t  isActive;
    uint8_t  isDefault;
};

struct ScamA2dpSessionProbe {
    uint8_t  foundSession;
    uint8_t  isAudioActive;
    uint8_t  processLoopbackSupported;
    uint8_t  reserved;
    uint32_t sessionProcessId;
    wchar_t  hostRenderEndpointId[256];
    wchar_t  hostRenderFriendlyName[256];
    wchar_t  sessionDisplayName[256];
};

typedef void (SCAM_CALL *ScamDeviceChangedCallback)(void* userContext);

SCAM_API int32_t SCAM_CALL scam_engine_create(void** outHandle);
SCAM_API void    SCAM_CALL scam_engine_destroy(void* handle);
SCAM_API int32_t SCAM_CALL scam_engine_start(void* handle, const ScamEngineConfig* config);
SCAM_API int32_t SCAM_CALL scam_engine_stop(void* handle);
SCAM_API int32_t SCAM_CALL scam_engine_get_telemetry(void* handle, ScamEngineTelemetry* outTelemetry);
SCAM_API int32_t SCAM_CALL scam_engine_enumerate_endpoints(
    void* handle,
    ScamEndpointInfoC* outArray,
    int32_t maxCount,
    int32_t* outCount);
SCAM_API int32_t SCAM_CALL scam_engine_probe_a2dp_session(
    void* handle,
    const wchar_t* sourceNameHint,
    ScamA2dpSessionProbe* outProbe);
SCAM_API int32_t SCAM_CALL scam_engine_register_device_callback(
    void* handle,
    ScamDeviceChangedCallback callback,
    void* userContext);

} // extern "C"
