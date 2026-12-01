#include "scam_audio_types.h"
#include "wasapi_audio_router.h"

#include <objbase.h>
#include <new>

extern "C" {

SCAM_API int32_t SCAM_CALL scam_engine_create(void** outHandle) {
    if (!outHandle) return E_POINTER;
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    auto* router = new (std::nothrow) scam::audio::WasapiAudioRouter();
    if (!router) return E_OUTOFMEMORY;

    HRESULT hr = router->Initialize();
    if (FAILED(hr)) {
        delete router;
        *outHandle = nullptr;
        return hr;
    }

    *outHandle = router;
    return S_OK;
}

SCAM_API void SCAM_CALL scam_engine_destroy(void* handle) {
    if (!handle) return;
    auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
    router->Stop();
    delete router;
}

SCAM_API int32_t SCAM_CALL scam_engine_start(void* handle, const ScamEngineConfig* config) {
    if (!handle || !config) return E_INVALIDARG;
    auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
    return router->Start(*config);
}

SCAM_API int32_t SCAM_CALL scam_engine_stop(void* handle) {
    if (!handle) return E_INVALIDARG;
    auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
    return router->Stop();
}

SCAM_API int32_t SCAM_CALL scam_engine_get_telemetry(void* handle, ScamEngineTelemetry* outTelemetry) {
    if (!handle || !outTelemetry) return E_INVALIDARG;
    auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
    router->GetTelemetry(*outTelemetry);
    return S_OK;
}

SCAM_API int32_t SCAM_CALL scam_engine_enumerate_endpoints(
    void* handle,
    ScamEndpointInfoC* outArray,
    int32_t maxCount,
    int32_t* outCount) {
    if (!handle) return E_INVALIDARG;
    auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
    return router->EnumerateEndpoints(outArray, maxCount, outCount);
}

SCAM_API int32_t SCAM_CALL scam_engine_probe_a2dp_session(
    void* handle,
    const wchar_t* sourceNameHint,
    ScamA2dpSessionProbe* outProbe) {
    if (!handle || !outProbe) return E_INVALIDARG;
    auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
    return router->ProbeA2dpSession(sourceNameHint, *outProbe);
}

SCAM_API int32_t SCAM_CALL scam_engine_register_device_callback(
    void* handle,
    ScamDeviceChangedCallback callback,
    void* userContext) {
    if (!handle) return E_INVALIDARG;
    auto* router = static_cast<scam::audio::WasapiAudioRouter*>(handle);
    router->RegisterDeviceCallback(callback, userContext);
    return S_OK;
}

} // extern "C"
