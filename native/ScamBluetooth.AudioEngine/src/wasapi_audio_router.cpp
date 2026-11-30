#include "wasapi_audio_router.h"
#include "process_loopback_capture.h"

#include <avrt.h>
#include <ksmedia.h>
#include <algorithm>
#include <cstring>

namespace scam::audio {

namespace {

constexpr REFERENCE_TIME kReftimesPerSec = 10000000LL;

void CopyWideTruncated(wchar_t* dst, std::size_t maxCount, const std::wstring& src) {
    if (maxCount == 0) return;
    const std::size_t n = std::min(maxCount - 1, src.size());
    wmemcpy(dst, src.c_str(), n);
    dst[n] = L'\0';
}

} // namespace

WasapiAudioRouter::WasapiAudioRouter()
    : enumerator_(std::make_unique<WasapiDeviceEnumerator>()) {
}

WasapiAudioRouter::~WasapiAudioRouter() {
    Stop();
    if (enumerator_) {
        enumerator_->Shutdown();
    }
}

HRESULT WasapiAudioRouter::Initialize() {
    return enumerator_->Initialize();
}

ParsedWaveFormat WasapiAudioRouter::ParseWaveFormat(const WAVEFORMATEX* fmt) {
    ParsedWaveFormat parsed{};
    if (!fmt) return parsed;

    parsed.sampleRate = fmt->nSamplesPerSec;
    parsed.channels = fmt->nChannels;
    parsed.bitsPerSample = fmt->wBitsPerSample;

    if (fmt->wFormatTag == WAVE_FORMAT_IEEE_FLOAT) {
        parsed.isFloat = true;
        parsed.valid = true;
    } else if (fmt->wFormatTag == WAVE_FORMAT_PCM) {
        parsed.isFloat = false;
        parsed.valid = true;
    } else if (fmt->wFormatTag == WAVE_FORMAT_EXTENSIBLE) {
        const auto* ext = reinterpret_cast<const WAVEFORMATEXTENSIBLE*>(fmt);
        parsed.bitsPerSample = ext->Format.wBitsPerSample;
        if (IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_IEEE_FLOAT)) {
            parsed.isFloat = true;
            parsed.valid = true;
        } else if (IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_PCM)) {
            parsed.isFloat = false;
            parsed.valid = true;
        }
    }
    return parsed;
}

void WasapiAudioRouter::BuildDefaultFloatFormat(uint32_t sampleRate, uint16_t channels, WAVEFORMATEXTENSIBLE& outFmt) {
    ZeroMemory(&outFmt, sizeof(outFmt));
    outFmt.Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
    outFmt.Format.nChannels = channels;
    outFmt.Format.nSamplesPerSec = sampleRate;
    outFmt.Format.wBitsPerSample = 32;
    outFmt.Format.nBlockAlign = static_cast<WORD>(channels * sizeof(float));
    outFmt.Format.nAvgBytesPerSec = sampleRate * outFmt.Format.nBlockAlign;
    outFmt.Format.cbSize = sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX);
    outFmt.Samples.wValidBitsPerSample = 32;
    outFmt.dwChannelMask = (channels == 1) ? SPEAKER_FRONT_CENTER : (SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT);
    outFmt.SubFormat = KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
}

void WasapiAudioRouter::SetStatusMessage(const wchar_t* msg) {
    std::lock_guard<std::mutex> lock(statusMutex_);
    statusMessage_ = msg ? msg : L"";
}

void WasapiAudioRouter::SetError(HRESULT hr, const wchar_t* msg) {
    lastErrorCode_.store(static_cast<int32_t>(hr), std::memory_order_relaxed);
    streamState_.store(SCAM_STATE_ERROR, std::memory_order_release);
    SetStatusMessage(msg);
}

HRESULT WasapiAudioRouter::Start(const ScamEngineConfig& config) {
    std::lock_guard<std::mutex> lock(lifecycleMutex_);
    Stop();

    streamState_.store(SCAM_STATE_STARTING, std::memory_order_release);
    lastErrorCode_.store(0, std::memory_order_relaxed);
    framesProcessed_.store(0, std::memory_order_relaxed);
    inputPeakL_.store(0.0f, std::memory_order_relaxed);
    inputPeakR_.store(0.0f, std::memory_order_relaxed);
    outputPeakL_.store(0.0f, std::memory_order_relaxed);
    outputPeakR_.store(0.0f, std::memory_order_relaxed);
    exclusiveActive_ = false;
    activeConfig_ = config;

    HRESULT hr = enumerator_->Initialize();
    if (FAILED(hr)) {
        SetError(hr, L"WASAPI DeviceEnumerator Initialisierung fehlgeschlagen.");
        return hr;
    }

    stopEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    captureEvent_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    renderEvent_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (!stopEvent_ || !captureEvent_ || !renderEvent_) {
        SetError(E_OUTOFMEMORY, L"Audio-Synchronisations-Events konnten nicht erstellt werden.");
        Stop();
        return E_OUTOFMEMORY;
    }

    // 1. Activate Capture Client (either isolated Process Loopback for A2DP Sink OR standard WASAPI endpoint)
    WAVEFORMATEXTENSIBLE loopbackFmt{};
    WAVEFORMATEX* captureMixFmt = nullptr;
    bool captureIsProcessLoopback = (config.useProcessLoopback != 0 && config.targetLoopbackPid != 0);

    if (captureIsProcessLoopback) {
        hr = ActivateProcessLoopbackAudioClient(config.targetLoopbackPid, true, &captureClient_);
        if (FAILED(hr) || !captureClient_) {
            SetError(hr, L"Process-Loopback für ScamBluetooth Speaker fehlgeschlagen (Windows 10 21H1+ erforderlich).");
            Stop();
            return hr;
        }
        const uint32_t targetRate = (config.preferredSampleRate > 0) ? config.preferredSampleRate : 48000;
        BuildDefaultFloatFormat(targetRate, 2, loopbackFmt);
        captureMixFmt = reinterpret_cast<WAVEFORMATEX*>(&loopbackFmt);
    } else {
        Microsoft::WRL::ComPtr<IMMDevice> inDev;
        hr = enumerator_->GetDeviceById(config.inputDeviceId, &inDev);
        if (FAILED(hr) || !inDev) {
            SetError(hr, L"Ausgewähltes Input-Gerät nicht gefunden oder getrennt.");
            Stop();
            return hr;
        }

        hr = inDev->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, reinterpret_cast<void**>(captureClient_.GetAddressOf()));
        if (FAILED(hr) || !captureClient_) {
            SetError(hr, L"Input-IAudioClient konnte nicht aktiviert werden.");
            Stop();
            return hr;
        }

        hr = captureClient_->GetMixFormat(&captureMixFmt);
        if (FAILED(hr) || !captureMixFmt) {
            SetError(hr, L"Input-MixFormat konnte nicht gelesen werden.");
            Stop();
            return hr;
        }
    }

    captureFormat_ = ParseWaveFormat(captureMixFmt);
    if (!captureFormat_.valid) {
        if (!captureIsProcessLoopback) CoTaskMemFree(captureMixFmt);
        SetError(AUDCLNT_E_UNSUPPORTED_FORMAT, L"Nicht unterstütztes Input-Audioformat.");
        Stop();
        return AUDCLNT_E_UNSUPPORTED_FORMAT;
    }

    const uint32_t reqFrames = std::clamp<uint32_t>(config.bufferFrames, 64, 2048);
    const REFERENCE_TIME reqDuration =
        (static_cast<REFERENCE_TIME>(reqFrames) * kReftimesPerSec) / std::max<uint32_t>(8000, captureFormat_.sampleRate);

    const DWORD captureFlags = AUDCLNT_STREAMFLAGS_EVENTCALLBACK |
        (captureIsProcessLoopback ? AUDCLNT_STREAMFLAGS_LOOPBACK : 0);

    hr = captureClient_->Initialize(
        AUDCLNT_SHAREMODE_SHARED,
        captureFlags,
        reqDuration,
        0,
        captureMixFmt,
        nullptr);

    if (!captureIsProcessLoopback) {
        CoTaskMemFree(captureMixFmt);
        captureMixFmt = nullptr;
    }

    if (FAILED(hr)) {
        SetError(hr, L"Input-AudioClient Initialize fehlgeschlagen.");
        Stop();
        return hr;
    }

    hr = captureClient_->SetEventHandle(captureEvent_);
    if (FAILED(hr)) {
        SetError(hr, L"Input SetEventHandle fehlgeschlagen.");
        Stop();
        return hr;
    }

    hr = captureClient_->GetBufferSize(&captureBufferFrames_);
    if (FAILED(hr)) captureBufferFrames_ = reqFrames;

    REFERENCE_TIME capLat = 0;
    if (SUCCEEDED(captureClient_->GetStreamLatency(&capLat))) {
        captureStreamLatencyMs_ = static_cast<float>(capLat) / 10000.0f;
    }

    hr = captureClient_->GetService(IID_PPV_ARGS(&captureService_));
    if (FAILED(hr)) {
        SetError(hr, L"IAudioCaptureClient konnte nicht bezogen werden.");
        Stop();
        return hr;
    }

    // 2. Activate Render Client
    Microsoft::WRL::ComPtr<IMMDevice> outDev;
    hr = enumerator_->GetDeviceById(config.outputDeviceId, &outDev);
    if (FAILED(hr) || !outDev) {
        SetError(hr, L"Ausgewähltes Output-Gerät nicht gefunden oder getrennt.");
        Stop();
        return hr;
    }

    hr = outDev->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, reinterpret_cast<void**>(renderClient_.GetAddressOf()));
    if (FAILED(hr) || !renderClient_) {
        SetError(hr, L"Output-IAudioClient konnte nicht aktiviert werden.");
        Stop();
        return hr;
    }

    WAVEFORMATEX* renderMixFmt = nullptr;
    hr = renderClient_->GetMixFormat(&renderMixFmt);
    if (FAILED(hr) || !renderMixFmt) {
        SetError(hr, L"Output-MixFormat konnte nicht gelesen werden.");
        Stop();
        return hr;
    }

    renderFormat_ = ParseWaveFormat(renderMixFmt);
    if (!renderFormat_.valid) {
        CoTaskMemFree(renderMixFmt);
        SetError(AUDCLNT_E_UNSUPPORTED_FORMAT, L"Nicht unterstütztes Output-Audioformat.");
        Stop();
        return AUDCLNT_E_UNSUPPORTED_FORMAT;
    }

    const REFERENCE_TIME outDuration =
        (static_cast<REFERENCE_TIME>(reqFrames) * kReftimesPerSec) / std::max<uint32_t>(8000, renderFormat_.sampleRate);

    bool initializedRender = false;
    if (config.preferExclusiveMode != 0) {
        REFERENCE_TIME defPeriod = 0;
        REFERENCE_TIME minPeriod = 0;
        renderClient_->GetDevicePeriod(&defPeriod, &minPeriod);
        const REFERENCE_TIME exclPeriod = std::max(minPeriod, outDuration);
        HRESULT exclHr = renderClient_->Initialize(
            AUDCLNT_SHAREMODE_EXCLUSIVE,
            AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
            exclPeriod,
            exclPeriod,
            renderMixFmt,
            nullptr);
        if (SUCCEEDED(exclHr)) {
            initializedRender = true;
            exclusiveActive_ = true;
        }
    }

    if (!initializedRender) {
        hr = renderClient_->Initialize(
            AUDCLNT_SHAREMODE_SHARED,
            AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
            outDuration,
            0,
            renderMixFmt,
            nullptr);
        exclusiveActive_ = false;
    }

    CoTaskMemFree(renderMixFmt);
    renderMixFmt = nullptr;

    if (FAILED(hr)) {
        SetError(hr, L"Output-AudioClient Initialize fehlgeschlagen.");
        Stop();
        return hr;
    }

    hr = renderClient_->SetEventHandle(renderEvent_);
    if (FAILED(hr)) {
        SetError(hr, L"Output SetEventHandle fehlgeschlagen.");
        Stop();
        return hr;
    }

    hr = renderClient_->GetBufferSize(&renderBufferFrames_);
    if (FAILED(hr)) renderBufferFrames_ = reqFrames;

    REFERENCE_TIME renLat = 0;
    if (SUCCEEDED(renderClient_->GetStreamLatency(&renLat))) {
        renderStreamLatencyMs_ = static_cast<float>(renLat) / 10000.0f;
    }

    hr = renderClient_->GetService(IID_PPV_ARGS(&renderService_));
    if (FAILED(hr)) {
        SetError(hr, L"IAudioRenderClient konnte nicht bezogen werden.");
        Stop();
        return hr;
    }

    // 3. Pre-allocate RingBuffer, Converter, and Scratch Buffers (NO allocation in real-time callbacks!)
    const std::size_t maxBlockFrames = std::max<std::size_t>(std::max(captureBufferFrames_, renderBufferFrames_), 4096);
    const std::size_t ringCapacitySamples = std::max<std::size_t>(reqFrames * 8, maxBlockFrames * 4) * renderFormat_.channels;
    ringBuffer_.Resize(ringCapacitySamples);

    converter_.Configure(
        captureFormat_.sampleRate,
        captureFormat_.channels,
        renderFormat_.sampleRate,
        renderFormat_.channels,
        maxBlockFrames);

    captureScratch_.assign(maxBlockFrames * captureFormat_.channels, 0.0f);
    renderScratch_.assign(maxBlockFrames * renderFormat_.channels, 0.0f);

    // Pre-fill initial silence to render buffer before starting
    BYTE* initData = nullptr;
    if (SUCCEEDED(renderService_->GetBuffer(renderBufferFrames_, &initData)) && initData) {
        std::memset(initData, 0, renderBufferFrames_ * renderFormat_.channels * (renderFormat_.bitsPerSample / 8));
        renderService_->ReleaseBuffer(renderBufferFrames_, AUDCLNT_BUFFERFLAGS_SILENT);
    }

    running_.store(true, std::memory_order_release);
    captureThread_ = std::thread(&WasapiAudioRouter::CaptureThreadProc, this);
    renderThread_ = std::thread(&WasapiAudioRouter::RenderThreadProc, this);

    hr = captureClient_->Start();
    if (FAILED(hr)) {
        SetError(hr, L"Input-Stream konnte nicht gestartet werden.");
        Stop();
        return hr;
    }

    hr = renderClient_->Start();
    if (FAILED(hr)) {
        SetError(hr, L"Output-Stream konnte nicht gestartet werden.");
        Stop();
        return hr;
    }

    streamState_.store(SCAM_STATE_RUNNING, std::memory_order_release);
    SetStatusMessage(converter_.IsResamplingActive()
        ? L"Aktives Routing (Resampling aktiv)"
        : L"Aktives Routing (Natives Format, Zero-Resample)");
    return S_OK;
}

HRESULT WasapiAudioRouter::Stop() {
    running_.store(false, std::memory_order_release);
    if (stopEvent_) {
        SetEvent(stopEvent_);
    }

    if (captureThread_.joinable()) {
        captureThread_.join();
    }
    if (renderThread_.joinable()) {
        renderThread_.join();
    }

    if (captureClient_) captureClient_->Stop();
    if (renderClient_) renderClient_->Stop();

    captureService_.Reset();
    captureClient_.Reset();
    renderService_.Reset();
    renderClient_.Reset();

    if (captureEvent_) { CloseHandle(captureEvent_); captureEvent_ = nullptr; }
    if (renderEvent_) { CloseHandle(renderEvent_); renderEvent_ = nullptr; }
    if (stopEvent_) { CloseHandle(stopEvent_); stopEvent_ = nullptr; }

    if (streamState_.load(std::memory_order_relaxed) != SCAM_STATE_ERROR) {
        streamState_.store(SCAM_STATE_STOPPED, std::memory_order_release);
        SetStatusMessage(L"Gestoppt");
    }
    return S_OK;
}

void WasapiAudioRouter::CaptureThreadProc() {
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    DWORD taskIndex = 0;
    HANDLE mmcss = AvSetMmThreadCharacteristicsW(L"Pro Audio", &taskIndex);

    HANDLE handles[2] = { stopEvent_, captureEvent_ };
    while (running_.load(std::memory_order_acquire)) {
        const DWORD waitRes = WaitForMultipleObjects(2, handles, FALSE, 250);
        if (waitRes == WAIT_OBJECT_0 || !running_.load(std::memory_order_acquire)) {
            break;
        }
        if (waitRes != WAIT_OBJECT_0 + 1 && waitRes != WAIT_TIMEOUT) {
            break;
        }

        UINT32 packetFrames = 0;
        HRESULT hr = captureService_->GetNextPacketSize(&packetFrames);
        if (FAILED(hr)) {
            SetError(hr, L"Input-Gerät getrennt oder Stream ungültig.");
            break;
        }

        while (packetFrames > 0 && running_.load(std::memory_order_acquire)) {
            BYTE* data = nullptr;
            UINT32 numFrames = 0;
            DWORD flags = 0;

            hr = captureService_->GetBuffer(&data, &numFrames, &flags, nullptr, nullptr);
            if (FAILED(hr)) {
                SetError(hr, L"Fehler beim Lesen vom Input-Buffer.");
                break;
            }

            if (numFrames > 0) {
                const std::size_t safeFrames = std::min<std::size_t>(numFrames, captureScratch_.size() / captureFormat_.channels);
                if (flags & AUDCLNT_BUFFERFLAGS_SILENT || data == nullptr) {
                    std::memset(captureScratch_.data(), 0, safeFrames * captureFormat_.channels * sizeof(float));
                } else {
                    AudioConverter::ConvertPcmToFloat(
                        data,
                        safeFrames,
                        captureFormat_.channels,
                        captureFormat_.bitsPerSample,
                        captureFormat_.isFloat,
                        captureScratch_.data());
                }

                const PeakLevels inPeaks = AudioConverter::MeasurePeaks(captureScratch_.data(), safeFrames, captureFormat_.channels);
                inputPeakL_.store(inPeaks.left, std::memory_order_relaxed);
                inputPeakR_.store(inPeaks.right, std::memory_order_relaxed);

                std::size_t outFrames = 0;
                const float* converted = converter_.Process(captureScratch_.data(), safeFrames, outFrames);
                if (outFrames > 0) {
                    ringBuffer_.Push(converted, outFrames * renderFormat_.channels);
                    framesProcessed_.fetch_add(outFrames, std::memory_order_relaxed);
                }
            }

            captureService_->ReleaseBuffer(numFrames);
            hr = captureService_->GetNextPacketSize(&packetFrames);
            if (FAILED(hr)) {
                SetError(hr, L"Input-Gerät getrennt.");
                break;
            }
        }
    }

    if (mmcss) AvRevertMmThreadCharacteristics(mmcss);
    CoUninitialize();
}

void WasapiAudioRouter::RenderThreadProc() {
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    DWORD taskIndex = 0;
    HANDLE mmcss = AvSetMmThreadCharacteristicsW(L"Pro Audio", &taskIndex);

    const std::size_t maxDriftSamples =
        std::max<std::size_t>(activeConfig_.bufferFrames, renderBufferFrames_) * 3 * renderFormat_.channels;

    HANDLE handles[2] = { stopEvent_, renderEvent_ };
    while (running_.load(std::memory_order_acquire)) {
        const DWORD waitRes = WaitForMultipleObjects(2, handles, FALSE, 250);
        if (waitRes == WAIT_OBJECT_0 || !running_.load(std::memory_order_acquire)) {
            break;
        }
        if (waitRes != WAIT_OBJECT_0 + 1 && waitRes != WAIT_TIMEOUT) {
            break;
        }

        UINT32 paddingFrames = 0;
        HRESULT hr = renderClient_->GetCurrentPadding(&paddingFrames);
        if (FAILED(hr)) {
            SetError(hr, L"Output-Gerät getrennt oder Stream ungültig.");
            break;
        }

        const UINT32 availableFrames = (renderBufferFrames_ > paddingFrames) ? (renderBufferFrames_ - paddingFrames) : 0;
        if (availableFrames == 0) continue;

        const std::size_t framesToWrite = std::min<std::size_t>(availableFrames, renderScratch_.size() / renderFormat_.channels);
        if (framesToWrite == 0) continue;

        // Keep long-running clock drift bounded
        ringBuffer_.TrimToMaxSamples(maxDriftSamples);

        const std::size_t neededSamples = framesToWrite * renderFormat_.channels;
        ringBuffer_.PopOrSilence(renderScratch_.data(), neededSamples);

        const PeakLevels outPeaks = AudioConverter::MeasurePeaks(renderScratch_.data(), framesToWrite, renderFormat_.channels);
        outputPeakL_.store(outPeaks.left, std::memory_order_relaxed);
        outputPeakR_.store(outPeaks.right, std::memory_order_relaxed);

        BYTE* dstData = nullptr;
        hr = renderService_->GetBuffer(static_cast<UINT32>(framesToWrite), &dstData);
        if (FAILED(hr) || !dstData) {
            SetError(hr, L"Fehler beim Schreiben in den Output-Buffer.");
            break;
        }

        AudioConverter::ConvertFloatToPcm(
            renderScratch_.data(),
            framesToWrite,
            renderFormat_.channels,
            renderFormat_.bitsPerSample,
            renderFormat_.isFloat,
            dstData);

        renderService_->ReleaseBuffer(static_cast<UINT32>(framesToWrite), 0);
    }

    if (mmcss) AvRevertMmThreadCharacteristics(mmcss);
    CoUninitialize();
}

void WasapiAudioRouter::GetTelemetry(ScamEngineTelemetry& outTelemetry) {
    ZeroMemory(&outTelemetry, sizeof(outTelemetry));
    outTelemetry.state = streamState_.load(std::memory_order_acquire);
    outTelemetry.lastErrorCode = lastErrorCode_.load(std::memory_order_relaxed);
    outTelemetry.inputSampleRate = captureFormat_.sampleRate;
    outTelemetry.outputSampleRate = renderFormat_.sampleRate;
    outTelemetry.inputChannels = captureFormat_.channels;
    outTelemetry.outputChannels = renderFormat_.channels;
    outTelemetry.effectiveBufferFrames = renderBufferFrames_;
    outTelemetry.resamplingActive = converter_.IsResamplingActive() ? 1u : 0u;
    outTelemetry.exclusiveModeActive = exclusiveActive_ ? 1u : 0u;

    const uint32_t bufferedFrames = renderFormat_.channels > 0
        ? static_cast<uint32_t>(ringBuffer_.AvailableRead() / renderFormat_.channels)
        : 0;

    const LatencyBreakdown lat = LatencyTracker::Compute(
        captureStreamLatencyMs_,
        renderStreamLatencyMs_,
        bufferedFrames,
        renderFormat_.sampleRate,
        static_cast<ScamTransportKind>(activeConfig_.inputTransportKind),
        static_cast<ScamTransportKind>(activeConfig_.outputTransportKind));

    outTelemetry.measuredEngineLatencyMs = lat.measuredEngineLatencyMs;
    outTelemetry.measuredBufferLatencyMs = lat.measuredBufferLatencyMs;
    outTelemetry.estimatedBluetoothLatencyMs = lat.estimatedBluetoothLatencyMs;

    outTelemetry.inputPeakLeft = inputPeakL_.load(std::memory_order_relaxed);
    outTelemetry.inputPeakRight = inputPeakR_.load(std::memory_order_relaxed);
    outTelemetry.outputPeakLeft = outputPeakL_.load(std::memory_order_relaxed);
    outTelemetry.outputPeakRight = outputPeakR_.load(std::memory_order_relaxed);
    outTelemetry.framesProcessed = framesProcessed_.load(std::memory_order_relaxed);
    outTelemetry.underrunCount = ringBuffer_.Underruns();
    outTelemetry.overrunCount = ringBuffer_.Overruns();

    std::lock_guard<std::mutex> lock(statusMutex_);
    CopyWideTruncated(outTelemetry.statusMessage, 256, statusMessage_);
}

HRESULT WasapiAudioRouter::EnumerateEndpoints(ScamEndpointInfoC* outArray, int32_t maxCount, int32_t* outCount) {
    if (!outCount) return E_POINTER;
    std::vector<ScamEndpointInfoC> endpoints;
    HRESULT hr = enumerator_->EnumerateEndpoints(endpoints);
    if (FAILED(hr)) {
        *outCount = 0;
        return hr;
    }

    const int32_t total = static_cast<int32_t>(endpoints.size());
    *outCount = total;
    if (outArray && maxCount > 0) {
        const int32_t toCopy = std::min(total, maxCount);
        std::memcpy(outArray, endpoints.data(), static_cast<std::size_t>(toCopy) * sizeof(ScamEndpointInfoC));
    }
    return S_OK;
}

void WasapiAudioRouter::RegisterDeviceCallback(ScamDeviceChangedCallback callback, void* userContext) {
    enumerator_->SetCallback(callback, userContext);
}

} // namespace scam::audio
