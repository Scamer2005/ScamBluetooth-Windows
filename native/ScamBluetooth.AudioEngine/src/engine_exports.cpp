#include "scam_audio_types.h"
#include "wasapi_audio_router.h"

#include <objbase.h>
#include <new>

extern "C" {

SCAM_API int32_t SCAM_CALL scam_engine_create(void** outHandle) {
    try {
        if (!outHandle) return E_POINTER;
        *outHandle = nullptr;
        CoInitializeEx(nullptr, COINIT_MULTITHREADED);

        auto* router = new (std::nothrow) scam::audio::WasapiAudioRouter();
        if (!router) return E_OUTOFMEMORY;

        HRESULT hr = router->Initialize();
        if (FAILED(hr)) {
            delete router;
            return hr;
        }

        *outHandle = router;
        return S_OK;
    } catch (...) {
        return E_FAIL;
    }
}

SCAM_API void SCAM_CALL scam_engine_destroy(void* handle) {
    try {
        if (!handle) return;
        auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
        router->RegisterDeviceCallback(nullptr, nullptr);
        router->Stop();
        delete router;
    } catch (...) {
        // Never allow C++ exceptions to cross the C ABI boundary
    }
}

SCAM_API int32_t SCAM_CALL scam_engine_start(void* handle, const ScamEngineConfig* config) {
    try {
        if (!handle || !config) return E_INVALIDARG;
        auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
        return router->Start(*config);
    } catch (...) {
        return E_FAIL;
    }
}

SCAM_API int32_t SCAM_CALL scam_engine_stop(void* handle) {
    try {
        if (!handle) return E_INVALIDARG;
        auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
        return router->Stop();
    } catch (...) {
        return E_FAIL;
    }
}

SCAM_API int32_t SCAM_CALL scam_engine_get_telemetry(void* handle, ScamEngineTelemetry* outTelemetry) {
    try {
        if (!handle || !outTelemetry) return E_INVALIDARG;
        auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
        router->GetTelemetry(*outTelemetry);
        return S_OK;
    } catch (...) {
        return E_FAIL;
    }
}

SCAM_API int32_t SCAM_CALL scam_engine_enumerate_endpoints(
    void* handle,
    ScamEndpointInfoC* outArray,
    int32_t maxCount,
    int32_t* outCount) {
    try {
        if (!handle || !outCount) return E_INVALIDARG;
        if (maxCount < 0) return E_INVALIDARG;
        auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
        return router->EnumerateEndpoints(outArray, maxCount, outCount);
    } catch (...) {
        return E_FAIL;
    }
}

SCAM_API int32_t SCAM_CALL scam_engine_probe_a2dp_session(
    void* handle,
    const wchar_t* sourceNameHint,
    ScamA2dpSessionProbe* outProbe) {
    try {
        if (!handle || !outProbe) return E_INVALIDARG;
        auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
        return router->ProbeA2dpSession(sourceNameHint, *outProbe);
    } catch (...) {
        return E_FAIL;
    }
}

SCAM_API int32_t SCAM_CALL scam_engine_register_device_callback(
    void* handle,
    ScamDeviceChangedCallback callback,
    void* userContext) {
    try {
        if (!handle) return E_INVALIDARG;
        auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
        router->RegisterDeviceCallback(callback, userContext);
        return S_OK;
    } catch (...) {
        return E_FAIL;
    }
}

} // extern "C"
