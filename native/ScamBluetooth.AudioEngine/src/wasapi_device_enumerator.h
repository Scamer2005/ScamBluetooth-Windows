#pragma once

#include "scam_audio_types.h"
#include <mmdeviceapi.h>
#include <wrl/client.h>
#include <atomic>
#include <mutex>
#include <string>
#include <vector>

namespace scam::audio {

class WasapiDeviceEnumerator final : public IMMNotificationClient {
public:
    WasapiDeviceEnumerator();
    ~WasapiDeviceEnumerator();

    HRESULT Initialize();
    void Shutdown();

    void SetCallback(ScamDeviceChangedCallback callback, void* userContext);
    HRESULT EnumerateEndpoints(std::vector<ScamEndpointInfoC>& outEndpoints);
    HRESULT GetDeviceById(const wchar_t* deviceId, IMMDevice** outDevice);
    IMMDeviceEnumerator* GetRawEnumerator() const { return enumerator_.Get(); }

    // IUnknown
    ULONG STDMETHODCALLTYPE AddRef() override;
    ULONG STDMETHODCALLTYPE Release() override;
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override;

    // IMMNotificationClient
    HRESULT STDMETHODCALLTYPE OnDeviceStateChanged(LPCWSTR pwstrDeviceId, DWORD dwNewState) override;
    HRESULT STDMETHODCALLTYPE OnDeviceAdded(LPCWSTR pwstrDeviceId) override;
    HRESULT STDMETHODCALLTYPE OnDeviceRemoved(LPCWSTR pwstrDeviceId) override;
    HRESULT STDMETHODCALLTYPE OnDefaultDeviceChanged(EDataFlow flow, ERole role, LPCWSTR pwstrDefaultDeviceId) override;
    HRESULT STDMETHODCALLTYPE OnPropertyValueChanged(LPCWSTR pwstrDeviceId, const PROPERTYKEY key) override;

private:
    ScamTransportKind ClassifyEndpoint(IMMDevice* device, const std::wstring& friendlyName) const;
    void NotifyChanged();

    std::atomic<ULONG> refCount_{1};
    Microsoft::WRL::ComPtr<IMMDeviceEnumerator> enumerator_;
    bool registered_{false};

    std::mutex callbackMutex_;
    ScamDeviceChangedCallback callback_{nullptr};
    void* userContext_{nullptr};
};

} // namespace scam::audio
