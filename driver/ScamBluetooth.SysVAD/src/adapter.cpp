#include "common.h"
#include <initguid.h>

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
