#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cfgmgr32.h>
#include <devguid.h>
#include <newdev.h>
#include <setupapi.h>
#include <initguid.h>

#include <algorithm>
#include <cstdio>
#include <cwctype>
#include <string>
#include <vector>

namespace {

constexpr wchar_t kHardwareId[] = L"ROOT\\ScamBluetoothAudio";

struct SystemCodeIntegrityInfo {
    ULONG Length;
    ULONG CodeIntegrityOptions;
};

constexpr ULONG kSystemCodeIntegrityInformation = 103;
constexpr ULONG kCodeIntegrityOptionTestSign = 0x00000002;

using NtQuerySystemInformationFn = LONG(NTAPI*)(ULONG, PVOID, ULONG, PULONG);

bool IsTestSigningEnabled() {
    HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    if (!ntdll) return false;
    auto fn = reinterpret_cast<NtQuerySystemInformationFn>(GetProcAddress(ntdll, "NtQuerySystemInformation"));
    if (!fn) return false;

    SystemCodeIntegrityInfo info{};
    info.Length = sizeof(info);
    ULONG retLen = 0;
    if (fn(kSystemCodeIntegrityInformation, &info, sizeof(info), &retLen) != 0) {
        return false;
    }
    return (info.CodeIntegrityOptions & kCodeIntegrityOptionTestSign) != 0;
}

std::wstring ToLower(std::wstring s) {
    std::transform(s.begin(), s.end(), s.begin(), [](wchar_t c) {
        return static_cast<wchar_t>(std::towlower(c));
    });
    return s;
}

bool HasScamHardwareId(HDEVINFO devInfo, SP_DEVINFO_DATA& devData) {
    DWORD regType = 0;
    DWORD reqSize = 0;
    SetupDiGetDeviceRegistryPropertyW(devInfo, &devData, SPDRP_HARDWAREID, &regType, nullptr, 0, &reqSize);
    if (reqSize == 0) return false;

    std::vector<wchar_t> buf(reqSize / sizeof(wchar_t) + 2, L'\0');
    if (!SetupDiGetDeviceRegistryPropertyW(
            devInfo,
            &devData,
            SPDRP_HARDWAREID,
            &regType,
            reinterpret_cast<PBYTE>(buf.data()),
            reqSize,
            nullptr)) {
        return false;
    }

    const std::wstring targetLower = ToLower(kHardwareId);
    const wchar_t* ptr = buf.data();
    while (*ptr != L'\0') {
        if (ToLower(ptr) == targetLower) {
            return true;
        }
        ptr += wcslen(ptr) + 1;
    }
    return false;
}

struct DriverProbeResult {
    bool rootDevicePresent{false};
    bool driverStarted{false};
    ULONG problemCode{0};
    bool testSigningEnabled{false};
};

DriverProbeResult ProbeRootDeviceStatus() {
    DriverProbeResult res{};
    res.testSigningEnabled = IsTestSigningEnabled();

    HDEVINFO devInfo = SetupDiGetClassDevsW(&GUID_DEVCLASS_MEDIA, L"ROOT", nullptr, DIGCF_PRESENT | DIGCF_ALLCLASSES);
    if (devInfo == INVALID_HANDLE_VALUE) {
        devInfo = SetupDiGetClassDevsW(&GUID_DEVCLASS_MEDIA, L"ROOT", nullptr, DIGCF_ALLCLASSES);
    }
    if (devInfo == INVALID_HANDLE_VALUE) {
        return res;
    }

    SP_DEVINFO_DATA devData{};
    devData.cbSize = sizeof(devData);
    for (DWORD idx = 0; SetupDiEnumDeviceInfo(devInfo, idx, &devData); ++idx) {
        if (!HasScamHardwareId(devInfo, devData)) {
            continue;
        }

        res.rootDevicePresent = true;
        ULONG devStatus = 0;
        ULONG prob = 0;
        if (CM_Get_DevNode_Status(&devStatus, &prob, devData.DevInst, 0) == CR_SUCCESS) {
            res.problemCode = prob;
            res.driverStarted = ((devStatus & DN_STARTED) != 0) && (prob == 0);
        }
        break;
    }

    SetupDiDestroyDeviceInfoList(devInfo);
    return res;
}

int PrintStatusJson() {
    const DriverProbeResult st = ProbeRootDeviceStatus();
    const char* msg = "Root-Geraet nicht angelegt.";
    if (st.driverStarted) {
        msg = "ScamBluetooth.SysVAD Root-Geraet aktiv und geladen.";
    } else if (st.rootDevicePresent && st.problemCode == 52) {
        msg = "Root-Geraet vorhanden, aber Treibersignatur durch Windows blockiert (Code 52 / Test-Signatur erforderlich).";
    } else if (st.rootDevicePresent) {
        msg = "Root-Geraet vorhanden, aber Treiber noch nicht aktiv.";
    }

    std::printf(
        "{\"rootDevicePresent\":%s,\"driverStarted\":%s,\"problemCode\":%lu,\"testSigningEnabled\":%s,\"message\":\"%s\"}\n",
        st.rootDevicePresent ? "true" : "false",
        st.driverStarted ? "true" : "false",
        static_cast<unsigned long>(st.problemCode),
        st.testSigningEnabled ? "true" : "false",
        msg);
    return 0;
}

int InstallDriver(const std::wstring& infPath) {
    if (infPath.empty() || GetFileAttributesW(infPath.c_str()) == INVALID_FILE_ATTRIBUTES) {
        std::fwprintf(stderr, L"INF file not found: %s\n", infPath.c_str());
        return 2;
    }

    DriverProbeResult existing = ProbeRootDeviceStatus();
    if (!existing.rootDevicePresent) {
        HDEVINFO devInfoList = SetupDiCreateDeviceInfoList(&GUID_DEVCLASS_MEDIA, nullptr);
        if (devInfoList == INVALID_HANDLE_VALUE) {
            std::fwprintf(stderr, L"SetupDiCreateDeviceInfoList failed (%lu)\n", GetLastError());
            return 3;
        }

        SP_DEVINFO_DATA devInfoData{};
        devInfoData.cbSize = sizeof(devInfoData);
        if (!SetupDiCreateDeviceInfoW(
                devInfoList,
                L"ScamBluetoothAudio",
                &GUID_DEVCLASS_MEDIA,
                L"ScamBluetooth Virtual Audio Device (WDM/KS)",
                nullptr,
                DICD_GENERATE_ID,
                &devInfoData)) {
            std::fwprintf(stderr, L"SetupDiCreateDeviceInfoW failed (%lu)\n", GetLastError());
            SetupDiDestroyDeviceInfoList(devInfoList);
            return 4;
        }

        // REG_MULTI_SZ requires double null termination
        const wchar_t multiSzHwId[] = L"ROOT\\ScamBluetoothAudio\0";
        if (!SetupDiSetDeviceRegistryPropertyW(
                devInfoList,
                &devInfoData,
                SPDRP_HARDWAREID,
                reinterpret_cast<const BYTE*>(multiSzHwId),
                sizeof(multiSzHwId))) {
            std::fwprintf(stderr, L"SetupDiSetDeviceRegistryPropertyW failed (%lu)\n", GetLastError());
            SetupDiDestroyDeviceInfoList(devInfoList);
            return 5;
        }

        if (!SetupDiCallClassInstaller(DIF_REGISTERDEVICE, devInfoList, &devInfoData)) {
            std::fwprintf(stderr, L"SetupDiCallClassInstaller(DIF_REGISTERDEVICE) failed (%lu)\n", GetLastError());
            SetupDiDestroyDeviceInfoList(devInfoList);
            return 6;
        }

        SetupDiDestroyDeviceInfoList(devInfoList);
    }

    BOOL rebootRequired = FALSE;
    if (!UpdateDriverForPlugAndPlayDevicesW(
            nullptr,
            kHardwareId,
            infPath.c_str(),
            INSTALLFLAG_FORCE,
            &rebootRequired)) {
        const DWORD err = GetLastError();
        std::fwprintf(stderr, L"UpdateDriverForPlugAndPlayDevicesW returned error %lu\n", err);
        PrintStatusJson();
        return static_cast<int>(err != 0 ? err : 7);
    }

    PrintStatusJson();
    return 0;
}

int UninstallDriver() {
    HDEVINFO devInfo = SetupDiGetClassDevsW(&GUID_DEVCLASS_MEDIA, L"ROOT", nullptr, DIGCF_ALLCLASSES);
    if (devInfo == INVALID_HANDLE_VALUE) {
        return 0;
    }

    SP_DEVINFO_DATA devData{};
    devData.cbSize = sizeof(devData);
    for (DWORD idx = 0; SetupDiEnumDeviceInfo(devInfo, idx, &devData); ++idx) {
        if (!HasScamHardwareId(devInfo, devData)) {
            continue;
        }
        SetupDiCallClassInstaller(DIF_REMOVE, devInfo, &devData);
    }

    SetupDiDestroyDeviceInfoList(devInfo);
    return 0;
}

} // namespace

int wmain(int argc, wchar_t* argv[]) {
    if (argc < 2) {
        return PrintStatusJson();
    }

    const std::wstring cmd = argv[1];
    if (cmd == L"--status") {
        return PrintStatusJson();
    }
    if (cmd == L"--install" && argc >= 3) {
        return InstallDriver(argv[2]);
    }
    if (cmd == L"--uninstall") {
        return UninstallDriver();
    }

    std::fwprintf(stderr, L"Usage: ScamBluetooth.DriverSetup.exe [--status | --install <infPath> | --uninstall]\n");
    return 1;
}
