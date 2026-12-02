#include "wasapi_device_enumerator.h"
#include "a2dp_session_resolver.h"

#include <audioclient.h>
#include <devpkey.h>
#include <functiondiscoverykeys_devpkey.h>
#include <wrl/implements.h>
#include <algorithm>
#include <cwctype>

namespace scam::audio {

namespace {

std::wstring ToLower(std::wstring s) {
    std::transform(s.begin(), s.end(), s.begin(), [](wchar_t c) { return static_cast<wchar_t>(std::towlower(c)); });
    return s;
}

void CopyTruncated(wchar_t* dst, std::size_t dstCount, const std::wstring& src) {
    if (dstCount == 0) return;
    const std::size_t n = std::min(dstCount - 1, src.size());
    wmemcpy(dst, src.c_str(), n);
    dst[n] = L'\0';
}

} // namespace

class WasapiDeviceEnumerator::NotificationSink final
    : public Microsoft::WRL::RuntimeClass<
          Microsoft::WRL::RuntimeClassFlags<Microsoft::WRL::ClassicCom>,
          Microsoft::WRL::FtmBase,
          IMMNotificationClient> {
public:
    explicit NotificationSink(WasapiDeviceEnumerator* owner) : owner_(owner) {}

    void Detach() {
        std::lock_guard<std::mutex> lock(ownerMutex_);
        owner_ = nullptr;
    }

    HRESULT STDMETHODCALLTYPE OnDeviceStateChanged(LPCWSTR, DWORD) override {
        ForwardNotify();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE OnDeviceAdded(LPCWSTR) override {
        ForwardNotify();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE OnDeviceRemoved(LPCWSTR) override {
        ForwardNotify();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE OnDefaultDeviceChanged(EDataFlow, ERole, LPCWSTR) override {
        ForwardNotify();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE OnPropertyValueChanged(LPCWSTR, const PROPERTYKEY) override {
        return S_OK;
    }

private:
    void ForwardNotify() {
        std::lock_guard<std::mutex> lock(ownerMutex_);
        if (owner_) {
            owner_->NotifyChanged();
        }
    }

    std::mutex ownerMutex_;
    WasapiDeviceEnumerator* owner_{nullptr};
};

WasapiDeviceEnumerator::WasapiDeviceEnumerator() = default;

WasapiDeviceEnumerator::~WasapiDeviceEnumerator() {
    Shutdown();
}

HRESULT WasapiDeviceEnumerator::Initialize() {
    std::lock_guard<std::mutex> lock(enumMutex_);
    if (enumerator_) {
        return S_OK;
    }

    CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    HRESULT hr = CoCreateInstance(
        __uuidof(MMDeviceEnumerator),
        nullptr,
        CLSCTX_ALL,
        IID_PPV_ARGS(&enumerator_));

    if (FAILED(hr) || !enumerator_) {
        enumerator_.Reset();
        return hr;
    }

    notificationSink_ = Microsoft::WRL::Make<NotificationSink>(this);
    if (notificationSink_) {
        hr = enumerator_->RegisterEndpointNotificationCallback(notificationSink_.Get());
        if (SUCCEEDED(hr)) {
            registered_ = true;
        } else {
            notificationSink_->Detach();
            notificationSink_.Reset();
        }
    }
    return S_OK;
}

void WasapiDeviceEnumerator::Shutdown() {
    SetCallback(nullptr, nullptr);

    std::lock_guard<std::mutex> lock(enumMutex_);
    if (notificationSink_) {
        notificationSink_->Detach();
    }
    if (enumerator_ && registered_ && notificationSink_) {
        enumerator_->UnregisterEndpointNotificationCallback(notificationSink_.Get());
    }
    registered_ = false;
    notificationSink_.Reset();
    enumerator_.Reset();
}

void WasapiDeviceEnumerator::SetCallback(ScamDeviceChangedCallback callback, void* userContext) {
    std::lock_guard<std::mutex> lock(callbackMutex_);
    callback_ = callback;
    userContext_ = userContext;
}

void WasapiDeviceEnumerator::NotifyChanged() {
    ScamDeviceChangedCallback cb = nullptr;
    void* ctx = nullptr;
    {
        std::lock_guard<std::mutex> lock(callbackMutex_);
        cb = callback_;
        ctx = userContext_;
    }
    if (cb) {
        cb(ctx);
    }
}

ScamTransportKind WasapiDeviceEnumerator::ClassifyEndpoint(IMMDevice* device, const std::wstring& friendlyName) const {
    const std::wstring lowerName = ToLower(friendlyName);

    if (lowerName.find(L"scambluetooth input") != std::wstring::npos) {
        return SCAM_TRANSPORT_VIRTUAL_SCAM_INPUT;
    }
    if (lowerName.find(L"scambluetooth output") != std::wstring::npos) {
        return SCAM_TRANSPORT_VIRTUAL_SCAM_OUTPUT;
    }

    Microsoft::WRL::ComPtr<IPropertyStore> props;
    if (SUCCEEDED(device->OpenPropertyStore(STGM_READ, &props)) && props) {
        PROPVARIANT var{};
        PropVariantInit(&var);

        if (SUCCEEDED(props->GetValue(PKEY_Device_EnumeratorName, &var)) && var.vt == VT_LPWSTR && var.pwszVal) {
            const std::wstring enumName = ToLower(var.pwszVal);
            PropVariantClear(&var);

            if (enumName.find(L"bthhfenum") != std::wstring::npos) {
                return SCAM_TRANSPORT_BLUETOOTH_HFP;
            }
            if (enumName.find(L"bthenum") != std::wstring::npos ||
                enumName.find(L"bthle") != std::wstring::npos ||
                enumName.find(L"btha2dp") != std::wstring::npos) {
                if (lowerName.find(L"hands-free") != std::wstring::npos ||
                    lowerName.find(L"ag audio") != std::wstring::npos ||
                    lowerName.find(L"headset") != std::wstring::npos) {
                    return SCAM_TRANSPORT_BLUETOOTH_HFP;
                }
                return SCAM_TRANSPORT_BLUETOOTH_A2DP;
            }
        } else {
            PropVariantClear(&var);
        }

        PropVariantInit(&var);
        if (SUCCEEDED(props->GetValue(PKEY_Device_InstanceId, &var)) && var.vt == VT_LPWSTR && var.pwszVal) {
            const std::wstring instId = ToLower(var.pwszVal);
            PropVariantClear(&var);
            if (instId.find(L"bthhfenum") != std::wstring::npos) {
                return SCAM_TRANSPORT_BLUETOOTH_HFP;
            }
            if (instId.find(L"bthenum") != std::wstring::npos || instId.find(L"btha2dp") != std::wstring::npos) {
                return SCAM_TRANSPORT_BLUETOOTH_A2DP;
            }
            if (instId.find(L"scambluetooth") != std::wstring::npos) {
                return (lowerName.find(L"input") != std::wstring::npos)
                    ? SCAM_TRANSPORT_VIRTUAL_SCAM_INPUT
                    : SCAM_TRANSPORT_VIRTUAL_SCAM_OUTPUT;
            }
        } else {
            PropVariantClear(&var);
        }
    }

    return SCAM_TRANSPORT_PHYSICAL;
}

HRESULT WasapiDeviceEnumerator::EnumerateEndpoints(std::vector<ScamEndpointInfoC>& outEndpoints) {
    outEndpoints.clear();
    HRESULT initHr = Initialize();
    if (FAILED(initHr)) return initHr;

    std::lock_guard<std::mutex> lock(enumMutex_);
    if (!enumerator_) return E_POINTER;

    CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    auto collectFlow = [&](EDataFlow flow, ScamEndpointDirection dir) -> HRESULT {
        std::wstring defaultId;
        Microsoft::WRL::ComPtr<IMMDevice> defDev;
        if (SUCCEEDED(enumerator_->GetDefaultAudioEndpoint(flow, eConsole, &defDev)) && defDev) {
            LPWSTR idStr = nullptr;
            if (SUCCEEDED(defDev->GetId(&idStr)) && idStr) {
                defaultId = idStr;
                CoTaskMemFree(idStr);
            }
        }

        Microsoft::WRL::ComPtr<IMMDeviceCollection> collection;
        HRESULT hr = enumerator_->EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE, &collection);
        if (FAILED(hr) || !collection) {
            return hr;
        }

        UINT count = 0;
        hr = collection->GetCount(&count);
        if (FAILED(hr)) return hr;

        for (UINT i = 0; i < count; ++i) {
            Microsoft::WRL::ComPtr<IMMDevice> dev;
            if (FAILED(collection->Item(i, &dev)) || !dev) continue;

            LPWSTR idRaw = nullptr;
            if (FAILED(dev->GetId(&idRaw)) || !idRaw) continue;
            std::wstring devId(idRaw);
            CoTaskMemFree(idRaw);

            std::wstring friendly = L"Unknown Audio Device";
            Microsoft::WRL::ComPtr<IPropertyStore> props;
            if (SUCCEEDED(dev->OpenPropertyStore(STGM_READ, &props)) && props) {
                PROPVARIANT var{};
                PropVariantInit(&var);
                if (SUCCEEDED(props->GetValue(PKEY_Device_FriendlyName, &var)) && var.vt == VT_LPWSTR && var.pwszVal) {
                    friendly = var.pwszVal;
                }
                PropVariantClear(&var);
            }

            uint32_t sampleRate = 48000;
            uint16_t channels = 2;
            Microsoft::WRL::ComPtr<IAudioClient> client;
            if (SUCCEEDED(dev->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, reinterpret_cast<void**>(client.GetAddressOf()))) && client) {
                WAVEFORMATEX* mixFmt = nullptr;
                if (SUCCEEDED(client->GetMixFormat(&mixFmt)) && mixFmt) {
                    sampleRate = mixFmt->nSamplesPerSec;
                    channels = mixFmt->nChannels;
                    CoTaskMemFree(mixFmt);
                }
            }

            ScamEndpointInfoC info{};
            CopyTruncated(info.id, 256, devId);
            CopyTruncated(info.friendlyName, 256, friendly);
            info.direction = static_cast<int32_t>(dir);
            info.transportKind = static_cast<int32_t>(ClassifyEndpoint(dev.Get(), friendly));
            info.defaultSampleRate = sampleRate;
            info.channels = channels;
            info.isActive = 1;
            info.isDefault = (!defaultId.empty() && defaultId == devId) ? 1 : 0;
            outEndpoints.push_back(info);
        }
        return S_OK;
    };

    HRESULT hrCap = collectFlow(eCapture, SCAM_DIR_CAPTURE);
    HRESULT hrRen = collectFlow(eRender, SCAM_DIR_RENDER);
    if (FAILED(hrCap) && FAILED(hrRen)) {
        return hrCap;
    }
    return S_OK;
}

HRESULT WasapiDeviceEnumerator::GetDeviceById(const wchar_t* deviceId, IMMDevice** outDevice) {
    if (!outDevice || !deviceId || deviceId[0] == L'\0') {
        return E_INVALIDARG;
    }
    *outDevice = nullptr;

    HRESULT initHr = Initialize();
    if (FAILED(initHr)) return initHr;

    std::lock_guard<std::mutex> lock(enumMutex_);
    if (!enumerator_) return E_POINTER;
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    if (_wcsicmp(deviceId, L"__DEFAULT_RENDER__") == 0) {
        return enumerator_->GetDefaultAudioEndpoint(eRender, eConsole, outDevice);
    }
    return enumerator_->GetDevice(deviceId, outDevice);
}

HRESULT WasapiDeviceEnumerator::ProbeA2dpSession(const wchar_t* sourceNameHint, ScamA2dpSessionProbe& outProbe) {
    HRESULT initHr = Initialize();
    if (FAILED(initHr)) return initHr;

    std::lock_guard<std::mutex> lock(enumMutex_);
    if (!enumerator_) return E_POINTER;
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    return A2dpSessionResolver::ProbeActiveA2dpSession(enumerator_.Get(), sourceNameHint, outProbe);
}

} // namespace scam::audio
