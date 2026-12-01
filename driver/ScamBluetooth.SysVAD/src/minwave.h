#pragma once

#include "common.h"
#include "loopback_pipe.h"

class ScamMiniportWaveRTStream;

class ScamMiniportWaveRT final
    : public IMiniportWaveRT,
      public CUnknown {
public:
    DECLARE_STD_UNKNOWN();
    explicit ScamMiniportWaveRT(PUNKNOWN UnknownOuter, SCAM_VIRTUAL_ENDPOINT_ROLE Role);
    ~ScamMiniportWaveRT() override;

    STDMETHODIMP Init(
        _In_ PUNKNOWN UnknownAdapter,
        _In_ PRESOURCELIST ResourceList,
        _In_ PPORTWAVERT Port) override;

    STDMETHODIMP GetDescription(_Out_ PPCFILTER_DESCRIPTOR* Description) override;
    STDMETHODIMP DataRangeIntersection(
        _In_ ULONG PinId,
        _In_ PKSDATARANGE DataRange,
        _In_ PKSDATARANGE MatchingDataRange,
        _In_ ULONG OutputBufferLength,
        _Out_writes_bytes_to_opt_(OutputBufferLength, *ResultantFormatLength) PVOID ResultantFormat,
        _Out_ PULONG ResultantFormatLength) override;

    STDMETHODIMP NewStream(
        _Out_ PMINIPORTWAVERTSTREAM* Stream,
        _In_ PPORTWAVERTSTREAM PortStream,
        _In_ ULONG Pin,
        _In_ BOOLEAN Capture,
        _In_ PKSDATAFORMAT DataFormat) override;

    STDMETHODIMP GetDeviceDescription(_Out_ PDEVICE_DESCRIPTION DeviceDescription) override;

    KernelLoopbackPipe& Pipe() { return pipe_; }
    SCAM_VIRTUAL_ENDPOINT_ROLE Role() const { return role_; }

private:
    SCAM_VIRTUAL_ENDPOINT_ROLE role_;
    PPORTWAVERT port_{nullptr};
    KernelLoopbackPipe pipe_{};
};

class ScamMiniportWaveRTStream final
    : public IMiniportWaveRTStreamNotification,
      public CUnknown {
public:
    DECLARE_STD_UNKNOWN();
    ScamMiniportWaveRTStream(
        PUNKNOWN UnknownOuter,
        ScamMiniportWaveRT* Miniport,
        PPORTWAVERTSTREAM PortStream,
        BOOLEAN Capture,
        PKSDATAFORMAT DataFormat);
    ~ScamMiniportWaveRTStream() override;

    STDMETHODIMP AllocateAudioBuffer(
        _In_ ULONG RequestedSize,
        _Out_ PMDL* AudioBufferMdl,
        _Out_ PULONG ActualSize,
        _Out_ PULONG OffsetFromFirstPage,
        _Out_ MEMORY_CACHING_TYPE* CacheType) override;

    STDMETHODIMP_(VOID) FreeAudioBuffer(
        _In_opt_ PMDL AudioBufferMdl,
        _In_ ULONG BufferSize) override;

    STDMETHODIMP GetClockRegister(_Out_ PKSRTAUDIO_HWREGISTER Register) override;
    STDMETHODIMP GetPositionRegister(_Out_ PKSRTAUDIO_HWREGISTER Register) override;
    STDMETHODIMP_(VOID) GetHWLatency(_Out_ PKSRTAUDIO_HWLATENCY HwLatency) override;
    STDMETHODIMP GetPosition(_Out_ PKSAUDIO_POSITION Position) override;
    STDMETHODIMP SetFormat(_In_ PKSDATAFORMAT DataFormat) override;
    STDMETHODIMP SetState(_In_ KSSTATE State) override;

    STDMETHODIMP AllocateBufferWithNotification(
        _In_ ULONG NotificationCount,
        _In_ ULONG RequestedSize,
        _Out_ PMDL* AudioBufferMdl,
        _Out_ PULONG ActualSize,
        _Out_ PULONG OffsetFromFirstPage,
        _Out_ MEMORY_CACHING_TYPE* CacheType) override;

    STDMETHODIMP_(VOID) FreeBufferWithNotification(
        _In_opt_ PMDL AudioBufferMdl,
        _In_ ULONG BufferSize) override;

    STDMETHODIMP RegisterNotificationEvent(_In_ PKEVENT NotificationEvent) override;
    STDMETHODIMP UnregisterNotificationEvent(_In_ PKEVENT NotificationEvent) override;

private:
    static KDEFERRED_ROUTINE DpcRoutine;
    void ProcessTimerTick();

    ScamMiniportWaveRT* miniport_{nullptr};
    PPORTWAVERTSTREAM portStream_{nullptr};
    BOOLEAN capture_{FALSE};
    ULONG bytesPerSecond_{48000 * 2 * 4};
    USHORT blockAlign_{8};

    PMDL dmaMdl_{nullptr};
    PUCHAR dmaBuffer_{nullptr};
    ULONG dmaBufferSize_{0};
    ULONG dmaOffset_{0};
    ULONG notificationCount_{0};
    ULONG currentBytePos_{0};
    ULONGLONG totalBytesTransferred_{0};
    KSSTATE state_{KSSTATE_STOP};

    KTIMER timer_{};
    KDPC dpc_{};
    PKEVENT registeredEvents_[4]{};
    ULONG eventCount_{0};
    KSPIN_LOCK eventLock_{};
};
