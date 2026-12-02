#pragma once

#include "scam_audio_types.h"
#include <mmdeviceapi.h>
#include <wrl/client.h>
#include <mutex>
#include <string>
#include <vector>

namespace scam::audio {

class WasapiDeviceEnumerator final {
public:
    WasapiDeviceEnumerator();
    ~WasapiDeviceEnumerator();

    HRESULT Initialize();
    void Shutdown();

    void SetCallback(ScamDeviceChangedCallback callback, void* userContext);
    HRESULT EnumerateEndpoints(std::vector<ScamEndpointInfoC>& outEndpoints);
    HRESULT GetDeviceById(const wchar_t* deviceId, IMMDevice** outDevice);
    HRESULT ProbeA2dpSession(const wchar_t* sourceNameHint, ScamA2dpSessionProbe& outProbe);

private:
    class NotificationSink;
    friend class NotificationSink;

    ScamTransportKind ClassifyEndpoint(IMMDevice* device, const std::wstring& friendlyName) const;
    void NotifyChanged();

    std::mutex enumMutex_;
    Microsoft::WRL::ComPtr<IMMDeviceEnumerator> enumerator_;
    Microsoft::WRL::ComPtr<NotificationSink> notificationSink_;
    bool registered_{false};

    std::mutex callbackMutex_;
    ScamDeviceChangedCallback callback_{nullptr};
    void* userContext_{nullptr};
};

} // namespace scam::audio
