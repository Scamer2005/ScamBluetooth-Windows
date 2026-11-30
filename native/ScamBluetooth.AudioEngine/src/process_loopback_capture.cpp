#include "process_loopback_capture.h"

#include <audioclientactivationparams.h>
#include <wrl/implements.h>
#include <windows.h>

namespace scam::audio {

namespace {

class ProcessLoopbackCompletionHandler final
    : public Microsoft::WRL::RuntimeClass<
          Microsoft::WRL::RuntimeClassFlags<Microsoft::WRL::ClassicCom>,
          Microsoft::WRL::FtmBase,
          IActivateAudioInterfaceCompletionHandler> {
public:
    ProcessLoopbackCompletionHandler() {
        completedEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    }

    ~ProcessLoopbackCompletionHandler() override {
        if (completedEvent_) {
            CloseHandle(completedEvent_);
            completedEvent_ = nullptr;
        }
    }

    HRESULT WaitAndGetClient(IAudioClient** outClient, DWORD timeoutMs = 5000) {
        if (!completedEvent_) return E_HANDLE;
        const DWORD waitRes = WaitForSingleObject(completedEvent_, timeoutMs);
        if (waitRes != WAIT_OBJECT_0) {
            return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        }
        if (FAILED(activateHr_)) {
            return activateHr_;
        }
        if (!audioClient_) {
            return E_POINTER;
        }
        *outClient = audioClient_.Detach();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE ActivateCompleted(IActivateAudioInterfaceAsyncOperation* operation) override {
        if (!operation) {
            activateHr_ = E_INVALIDARG;
            SetEvent(completedEvent_);
            return S_OK;
        }

        HRESULT opHr = E_FAIL;
        Microsoft::WRL::ComPtr<IUnknown> unk;
        HRESULT hr = operation->GetActivateResult(&opHr, &unk);
        if (FAILED(hr)) {
            activateHr_ = hr;
        } else if (FAILED(opHr)) {
            activateHr_ = opHr;
        } else if (unk) {
            activateHr_ = unk.As(&audioClient_);
        } else {
            activateHr_ = E_NOINTERFACE;
        }

        SetEvent(completedEvent_);
        return S_OK;
    }

private:
    HANDLE completedEvent_{nullptr};
    HRESULT activateHr_{E_FAIL};
    Microsoft::WRL::ComPtr<IAudioClient> audioClient_;
};

} // namespace

HRESULT ActivateProcessLoopbackAudioClient(uint32_t targetProcessId,
                                           bool includeProcessTree,
                                           IAudioClient** outAudioClient) {
    if (!outAudioClient || targetProcessId == 0) {
        return E_INVALIDARG;
    }
    *outAudioClient = nullptr;

    AUDIOCLIENT_ACTIVATION_PARAMS params{};
    params.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
    params.ProcessLoopbackParams.TargetProcessId = targetProcessId;
    params.ProcessLoopbackParams.ProcessLoopbackMode = includeProcessTree
        ? PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
        : PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE;

    PROPVARIANT propVar{};
    propVar.vt = VT_BLOB;
    propVar.blob.cbSize = sizeof(params);
    propVar.blob.pBlobData = reinterpret_cast<BYTE*>(&params);

    auto handler = Microsoft::WRL::Make<ProcessLoopbackCompletionHandler>();
    if (!handler) {
        return E_OUTOFMEMORY;
    }

    Microsoft::WRL::ComPtr<IActivateAudioInterfaceAsyncOperation> asyncOp;
    HRESULT hr = ActivateAudioInterfaceAsync(
        VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
        __uuidof(IAudioClient),
        &propVar,
        handler.Get(),
        &asyncOp);

    if (FAILED(hr)) {
        return hr;
    }

    return handler->WaitAndGetClient(outAudioClient);
}

} // namespace scam::audio
