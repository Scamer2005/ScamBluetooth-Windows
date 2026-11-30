#include "wasapi_device_enumerator.h"

#include <audioclient.h>
#include <devpkey.h>
#include <functiondiscoverykeys_devpkey.h>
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

WasapiDeviceEnumerator::WasapiDeviceEnumerator() = default;

WasapiDeviceEnumerator::~WasapiDeviceEnumerator() {
    Shutdown();
}

HRESULT WasapiDeviceEnumerator::Initialize() {
    if (enumerator_) {
        return S_OK;
    }

    HRESULT hr = CoCreateInstance(
        __uuidof(MMDeviceEnumerator),
        nullptr,
        CLSCTX_ALL,
        IID_PPV_ARGS(&enumerator_));

    if (FAILED(hr)) {
        return hr;
    }

    hr = enumerator_->RegisterEndpointNotificationCallback(this);
    if (SUCCEEDED(hr)) {
        registered_ = true;
    }
    return hr;
}

void WasapiDeviceEnumerator::Shutdown() {
    if (enumerator_ && registered_) {
        enumerator_->UnregisterEndpointNotificationCallback(this);
        registered_ = false;
    }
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

    // Check explicit ScamBluetooth virtual driver endpoints first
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
    if (!enumerator_) {
        HRESULT hr = Initialize();
        if (FAILED(hr)) return hr;
    }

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
    return SUCCEEDED(hrCap) ? hrRen : hrCap;
}

HRESULT WasapiDeviceEnumerator::GetDeviceById(const wchar_t* deviceId, IMMDevice** outDevice) {
    if (!outDevice || !deviceId || deviceId[0] == L'\0') {
        return E_INVALIDARG;
    }
    if (!enumerator_) {
        HRESULT hr = Initialize();
        if (FAILED(hr)) return hr;
    }
    return enumerator_->GetDevice(deviceId, outDevice);
}

ULONG STDMETHODCALLTYPE WasapiDeviceEnumerator::AddRef() {
    return ++refCount_;
}

ULONG STDMETHODCALLTYPE WasapiDeviceEnumerator::Release() {
    const ULONG c = --refCount_;
    if (c == 0) {
        delete this;
    }
    return c;
}

HRESULT STDMETHODCALLTYPE WasapiDeviceEnumerator::QueryInterface(REFIID riid, void** ppvObject) {
    if (!ppvObject) return E_POINTER;
    if (riid == __uuidof(IUnknown) || riid == __uuidof(IMMNotificationClient)) {
        *ppvObject = static_cast<IMMNotificationClient*>(this);
        AddRef();
        return S_OK;
    }
    *ppvObject = nullptr;
    return E_NOINTERFACE;
}

HRESULT STDMETHODCALLTYPE WasapiDeviceEnumerator::OnDeviceStateChanged(LPCWSTR, DWORD) {
    NotifyChanged();
    return S_OK;
}

HRESULT STDMETHODCALLTYPE WasapiDeviceEnumerator::OnDeviceAdded(LPCWSTR) {
    NotifyChanged();
    return S_OK;
}

HRESULT STDMETHODCALLTYPE WasapiDeviceEnumerator::OnDeviceRemoved(LPCWSTR) {
    NotifyChanged();
    return S_OK;
}

HRESULT STDMETHODCALLTYPE WasapiDeviceEnumerator::OnDefaultDeviceChanged(EDataFlow, ERole, LPCWSTR) {
    NotifyChanged();
    return S_OK;
}

HRESULT STDMETHODCALLTYPE WasapiDeviceEnumerator::OnPropertyValueChanged(LPCWSTR, const PROPERTYKEY) {
    return S_OK;
}

} // namespace scam::audio
