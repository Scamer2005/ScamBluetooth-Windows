#include "common.h"

extern "C" {
    // {00000000-0000-0000-C000-000000000046}
    const GUID IID_IUnknown =
        { 0x00000000, 0x0000, 0x0000, { 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46 } };

    // {B4C90A25-5791-11D0-86F9-00A0C911B544}
    const GUID IID_IMiniport =
        { 0xB4C90A25, 0x5791, 0x11D0, { 0x86, 0xF9, 0x00, 0xA0, 0xC9, 0x11, 0xB5, 0x44 } };

    // {B4C90A31-5791-11D0-86F9-00A0C911B544}
    const GUID CLSID_PortTopology =
        { 0xB4C90A31, 0x5791, 0x11D0, { 0x86, 0xF9, 0x00, 0xA0, 0xC9, 0x11, 0xB5, 0x44 } };

    // {B4C90A32-5791-11D0-86F9-00A0C911B544}
    const GUID IID_IMiniportTopology =
        { 0xB4C90A32, 0x5791, 0x11D0, { 0x86, 0xF9, 0x00, 0xA0, 0xC9, 0x11, 0xB5, 0x44 } };

    // {00946704-370F-4510-B99A-868ED6026074}
    const GUID CLSID_PortWaveRT =
        { 0x00946704, 0x370F, 0x4510, { 0xB9, 0x9A, 0x86, 0x8E, 0xD6, 0x02, 0x60, 0x74 } };

    // {00946705-370F-4510-B99A-868ED6026074}
    const GUID IID_IMiniportWaveRT =
        { 0x00946705, 0x370F, 0x4510, { 0xB9, 0x9A, 0x86, 0x8E, 0xD6, 0x02, 0x60, 0x74 } };

    // {00946706-370F-4510-B99A-868ED6026074}
    const GUID IID_IMiniportWaveRTStream =
        { 0x00946706, 0x370F, 0x4510, { 0xB9, 0x9A, 0x86, 0x8E, 0xD6, 0x02, 0x60, 0x74 } };

    // {23759128-96F1-423B-AB4D-81635B09C30B}
    const GUID IID_IMiniportWaveRTStreamNotification =
        { 0x23759128, 0x96F1, 0x423B, { 0xAB, 0x4D, 0x81, 0x63, 0x5B, 0x09, 0xC3, 0x0B } };
}


namespace {

NTSTATUS InstallSubdevicePair(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp,
    _In_ PWCHAR WaveName,
    _In_ PWCHAR TopoName,
    _In_ SCAM_VIRTUAL_ENDPOINT_ROLE Role) {
    PPORT portWave = nullptr;
    PUNKNOWN miniportWave = nullptr;
    PPORT portTopo = nullptr;
    PUNKNOWN miniportTopo = nullptr;

    NTSTATUS ntStatus = PcNewPort(&portWave, CLSID_PortWaveRT);
    if (!NT_SUCCESS(ntStatus)) return ntStatus;

    ntStatus = CreateScamMiniportWaveRT(&miniportWave, CLSID_NULL, nullptr, NonPagedPoolNx, Role);
    if (NT_SUCCESS(ntStatus)) {
        ntStatus = portWave->Init(DeviceObject, Irp, miniportWave, nullptr, nullptr);
    }
    if (NT_SUCCESS(ntStatus)) {
        ntStatus = PcRegisterSubdevice(DeviceObject, WaveName, portWave);
    }

    if (NT_SUCCESS(ntStatus)) {
        ntStatus = PcNewPort(&portTopo, CLSID_PortTopology);
    }
    if (NT_SUCCESS(ntStatus)) {
        ntStatus = CreateScamMiniportTopology(&miniportTopo, CLSID_NULL, nullptr, NonPagedPoolNx, Role);
    }
    if (NT_SUCCESS(ntStatus)) {
        ntStatus = portTopo->Init(DeviceObject, Irp, miniportTopo, nullptr, nullptr);
    }
    if (NT_SUCCESS(ntStatus)) {
        ntStatus = PcRegisterSubdevice(DeviceObject, TopoName, portTopo);
    }
    if (NT_SUCCESS(ntStatus)) {
        ntStatus = PcRegisterPhysicalConnection(DeviceObject, portWave, 1, portTopo, 0);
    }

    if (miniportTopo) miniportTopo->Release();
    if (portTopo) portTopo->Release();
    if (miniportWave) miniportWave->Release();
    if (portWave) portWave->Release();
    return ntStatus;
}

NTSTATUS StartDevice(_In_ PDEVICE_OBJECT DeviceObject, _In_ PIRP Irp, _In_ PRESOURCELIST) {
    NTSTATUS status = InstallSubdevicePair(
        DeviceObject,
        Irp,
        const_cast<PWCHAR>(L"ScamInputWave"),
        const_cast<PWCHAR>(L"ScamInputTopo"),
        ScamRoleInputDevice);

    if (NT_SUCCESS(status)) {
        status = InstallSubdevicePair(
            DeviceObject,
            Irp,
            const_cast<PWCHAR>(L"ScamOutputWave"),
            const_cast<PWCHAR>(L"ScamOutputTopo"),
            ScamRoleOutputDevice);
    }
    return status;
}

NTSTATUS AddDevice(_In_ PDRIVER_OBJECT DriverObject, _In_ PDEVICE_OBJECT PhysicalDeviceObject) {
    return PcAddAdapterDevice(
        DriverObject,
        PhysicalDeviceObject,
        StartDevice,
        4,
        0);
}

} // namespace

extern "C" NTSTATUS DriverEntry(_In_ PDRIVER_OBJECT DriverObject, _In_ PUNICODE_STRING RegistryPathName) {
    return PcInitializeAdapterDriver(DriverObject, RegistryPathName, AddDevice);
}
