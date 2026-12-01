#include "a2dp_session_resolver.h"

#include <audiopolicy.h>
#include <functiondiscoverykeys_devpkey.h>
#include <wrl/client.h>
#include <algorithm>
#include <cstring>
#include <cwctype>
#include <string>

namespace scam::audio {

namespace {

using RtlGetVersionFn = LONG(WINAPI*)(OSVERSIONINFOEXW*);

std::wstring ToLower(std::wstring s) {
    std::transform(s.begin(), s.end(), s.begin(), [](wchar_t c) {
        return static_cast<wchar_t>(std::towlower(c));
    });
    return s;
}

void CopyTrunc(wchar_t* dst, std::size_t dstCount, const std::wstring& src) {
    if (!dst || dstCount == 0) return;
    const std::size_t n = std::min(dstCount - 1, src.size());
    wmemcpy(dst, src.c_str(), n);
    dst[n] = L'\0';
}

bool ContainsInsensitive(const std::wstring& haystackLower, const std::wstring& needleLower) {
    return !needleLower.empty() && haystackLower.find(needleLower) != std::wstring::npos;
}

std::wstring ReadFriendlyName(IMMDevice* dev) {
    if (!dev) return L"";
    Microsoft::WRL::ComPtr<IPropertyStore> props;
    if (SUCCEEDED(dev->OpenPropertyStore(STGM_READ, &props)) && props) {
        PROPVARIANT var{};
        PropVariantInit(&var);
        if (SUCCEEDED(props->GetValue(PKEY_Device_FriendlyName, &var)) && var.vt == VT_LPWSTR && var.pwszVal) {
            std::wstring name(var.pwszVal);
            PropVariantClear(&var);
            return name;
        }
        PropVariantClear(&var);
    }
    return L"";
}

} // namespace

bool A2dpSessionResolver::IsProcessLoopbackSupported() {
    HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    if (!ntdll) return false;

    auto rtlGetVersion = reinterpret_cast<RtlGetVersionFn>(GetProcAddress(ntdll, "RtlGetVersion"));
    if (!rtlGetVersion) return false;

    OSVERSIONINFOEXW osvi{};
    osvi.dwOSVersionInfoSize = sizeof(osvi);
    if (rtlGetVersion(&osvi) != 0) return false;

    return (osvi.dwMajorVersion > 10) ||
           (osvi.dwMajorVersion == 10 && osvi.dwBuildNumber >= 20348);
}

HRESULT A2dpSessionResolver::ProbeActiveA2dpSession(
    IMMDeviceEnumerator* enumerator,
    const wchar_t* sourceNameHint,
    ScamA2dpSessionProbe& outProbe) {
    std::memset(&outProbe, 0, sizeof(outProbe));
    outProbe.processLoopbackSupported = IsProcessLoopbackSupported() ? 1 : 0;

    if (!enumerator) return E_INVALIDARG;

    const std::wstring hintLower = sourceNameHint ? ToLower(sourceNameHint) : L"";

    // Read system default render endpoint first as deterministic fallback
    std::wstring defaultRenderId;
    std::wstring defaultRenderName;
    {
        Microsoft::WRL::ComPtr<IMMDevice> defDev;
        if (SUCCEEDED(enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &defDev)) && defDev) {
            LPWSTR rawId = nullptr;
            if (SUCCEEDED(defDev->GetId(&rawId)) && rawId) {
                defaultRenderId = rawId;
                CoTaskMemFree(rawId);
            }
            defaultRenderName = ReadFriendlyName(defDev.Get());
        }
    }

    CopyTrunc(outProbe.hostRenderEndpointId, 256, defaultRenderId);
    CopyTrunc(outProbe.hostRenderFriendlyName, 256, defaultRenderName);

    Microsoft::WRL::ComPtr<IMMDeviceCollection> collection;
    HRESULT hr = enumerator->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &collection);
    if (FAILED(hr) || !collection) {
        return hr;
    }

    UINT devCount = 0;
    hr = collection->GetCount(&devCount);
    if (FAILED(hr)) return hr;

    int bestScore = -1;

    for (UINT d = 0; d < devCount; ++d) {
        Microsoft::WRL::ComPtr<IMMDevice> dev;
        if (FAILED(collection->Item(d, &dev)) || !dev) continue;

        LPWSTR rawDevId = nullptr;
        if (FAILED(dev->GetId(&rawDevId)) || !rawDevId) continue;
        std::wstring devId(rawDevId);
        CoTaskMemFree(rawDevId);

        const std::wstring devFriendly = ReadFriendlyName(dev.Get());

        Microsoft::WRL::ComPtr<IAudioSessionManager2> mgr;
        if (FAILED(dev->Activate(__uuidof(IAudioSessionManager2), CLSCTX_ALL, nullptr, reinterpret_cast<void**>(mgr.GetAddressOf()))) || !mgr) {
            continue;
        }

        Microsoft::WRL::ComPtr<IAudioSessionEnumerator> sessEnum;
        if (FAILED(mgr->GetSessionEnumerator(&sessEnum)) || !sessEnum) {
            continue;
        }

        int sessCount = 0;
        if (FAILED(sessEnum->GetCount(&sessCount))) continue;

        for (int s = 0; s < sessCount; ++s) {
            Microsoft::WRL::ComPtr<IAudioSessionControl> ctrl;
            if (FAILED(sessEnum->GetSession(s, &ctrl)) || !ctrl) continue;

            Microsoft::WRL::ComPtr<IAudioSessionControl2> ctrl2;
            if (FAILED(ctrl.As(&ctrl2)) || !ctrl2) continue;

            AudioSessionState state = AudioSessionStateInactive;
            ctrl->GetState(&state);
            if (state == AudioSessionStateExpired) continue;

            std::wstring displayName;
            LPWSTR rawDisp = nullptr;
            if (SUCCEEDED(ctrl->GetDisplayName(&rawDisp)) && rawDisp) {
                displayName = rawDisp;
                CoTaskMemFree(rawDisp);
            }

            std::wstring sessId;
            LPWSTR rawSessId = nullptr;
            if (SUCCEEDED(ctrl2->GetSessionIdentifier(&rawSessId)) && rawSessId) {
                sessId = rawSessId;
                CoTaskMemFree(rawSessId);
            }

            std::wstring instId;
            LPWSTR rawInstId = nullptr;
            if (SUCCEEDED(ctrl2->GetSessionInstanceIdentifier(&rawInstId)) && rawInstId) {
                instId = rawInstId;
                CoTaskMemFree(rawInstId);
            }

            const std::wstring combinedLower = ToLower(displayName + L" " + sessId + L" " + instId);
            const bool matchesA2dpTag =
                ContainsInsensitive(combinedLower, L"a2dp snk") ||
                ContainsInsensitive(combinedLower, L"a2dpsnk") ||
                ContainsInsensitive(combinedLower, L"btha2dp") ||
                ContainsInsensitive(combinedLower, L"bluetooth a2dp");
            const bool matchesHint = !hintLower.empty() && ContainsInsensitive(combinedLower, hintLower);

            if (!matchesA2dpTag && !matchesHint) {
                continue;
            }

            int score = 0;
            if (matchesA2dpTag) score += 10;
            if (matchesHint) score += 8;
            if (state == AudioSessionStateActive) score += 20;
            if (devId == defaultRenderId) score += 2;

            if (score > bestScore) {
                bestScore = score;
                DWORD pid = 0;
                ctrl2->GetProcessId(&pid);

                outProbe.foundSession = 1;
                outProbe.isAudioActive = (state == AudioSessionStateActive) ? 1 : 0;
                outProbe.sessionProcessId = static_cast<uint32_t>(pid);
                CopyTrunc(outProbe.hostRenderEndpointId, 256, devId);
                CopyTrunc(outProbe.hostRenderFriendlyName, 256, devFriendly);

                std::wstring chosenLabel = !displayName.empty() ? displayName : sessId;
                CopyTrunc(outProbe.sessionDisplayName, 256, chosenLabel);
            }
        }
    }

    return S_OK;
}

} // namespace scam::audio
