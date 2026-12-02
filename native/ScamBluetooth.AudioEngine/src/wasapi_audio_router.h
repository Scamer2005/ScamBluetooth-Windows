#pragma once

#include "audio_converter.h"
#include "latency_tracker.h"
#include "lockfree_ring_buffer.h"
#include "scam_audio_types.h"
#include "wasapi_device_enumerator.h"

#include <audioclient.h>
#include <atomic>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

namespace scam::audio {

struct ParsedWaveFormat {
    uint32_t sampleRate{48000};
    uint16_t channels{2};
    uint16_t bitsPerSample{32};
    bool isFloat{true};
    bool valid{false};
};

class WasapiAudioRouter {
public:
    WasapiAudioRouter();
    ~WasapiAudioRouter();

    HRESULT Initialize();
    HRESULT Start(const ScamEngineConfig& config);
    HRESULT Stop();

    void GetTelemetry(ScamEngineTelemetry& outTelemetry);
    HRESULT EnumerateEndpoints(ScamEndpointInfoC* outArray, int32_t maxCount, int32_t* outCount);
    HRESULT ProbeA2dpSession(const wchar_t* sourceNameHint, ScamA2dpSessionProbe& outProbe);
    void RegisterDeviceCallback(ScamDeviceChangedCallback callback, void* userContext);

private:
    HRESULT StopLocked();
    void CaptureThreadProc();
    void RenderThreadProc();
    void SetStatusMessage(const wchar_t* msg);
    void SetError(HRESULT hr, const wchar_t* msg);

    static ParsedWaveFormat ParseWaveFormat(const WAVEFORMATEX* fmt);
    static void BuildDefaultFloatFormat(uint32_t sampleRate, uint16_t channels, WAVEFORMATEXTENSIBLE& outFmt);

    std::unique_ptr<WasapiDeviceEnumerator> enumerator_;
    std::mutex lifecycleMutex_;

    ScamEngineConfig activeConfig_{};
    ParsedWaveFormat captureFormat_{};
    ParsedWaveFormat renderFormat_{};

    Microsoft::WRL::ComPtr<IAudioClient> captureClient_;
    Microsoft::WRL::ComPtr<IAudioCaptureClient> captureService_;
    Microsoft::WRL::ComPtr<IAudioClient> renderClient_;
    Microsoft::WRL::ComPtr<IAudioRenderClient> renderService_;

    HANDLE captureEvent_{nullptr};
    HANDLE renderEvent_{nullptr};
    HANDLE stopEvent_{nullptr};

    uint32_t captureBufferFrames_{480};
    uint32_t renderBufferFrames_{480};
    float captureStreamLatencyMs_{0.0f};
    float renderStreamLatencyMs_{0.0f};
    bool exclusiveActive_{false};
    bool captureUsesPolling_{false};
    bool passthroughMonitorOnly_{false};

    LockFreeRingBuffer ringBuffer_;
    AudioConverter converter_;

    // Pre-allocated thread-local scratch buffers (allocated only in Start())
    std::vector<float> captureScratch_;
    std::vector<float> renderScratch_;

    std::thread captureThread_;
    std::thread renderThread_;

    std::atomic<bool> running_{false};
    std::atomic<int32_t> streamState_{SCAM_STATE_STOPPED};
    std::atomic<int32_t> lastErrorCode_{0};
    std::atomic<int32_t> captureModeKind_{SCAM_CAPTURE_DIRECT_ENDPOINT};
    std::atomic<uint64_t> framesProcessed_{0};

    std::atomic<float> inputPeakL_{0.0f};
    std::atomic<float> inputPeakR_{0.0f};
    std::atomic<float> outputPeakL_{0.0f};
    std::atomic<float> outputPeakR_{0.0f};

    std::mutex statusMutex_;
    std::wstring statusMessage_{L"Bereit"};
    std::wstring activeSessionInfo_;
};

} // namespace scam::audio
