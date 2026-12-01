#include "minwave.h"

namespace {

static KSDATARANGE_AUDIO ScamAudioDataRanges[] = {
    {
        {
            sizeof(KSDATARANGE_AUDIO),
            0,
            0,
            0,
            STATICGUIDOF(KSDATAFORMAT_TYPE_AUDIO),
            STATICGUIDOF(KSDATAFORMAT_SUBTYPE_IEEE_FLOAT),
            STATICGUIDOF(KSDATAFORMAT_SPECIFIER_WAVEFORMATEX)
        },
        SCAM_MAX_CHANNELS,
        32,
        32,
        SCAM_MIN_SAMPLE_RATE,
        SCAM_MAX_SAMPLE_RATE
    },
    {
        {
            sizeof(KSDATARANGE_AUDIO),
            0,
            0,
            0,
            STATICGUIDOF(KSDATAFORMAT_TYPE_AUDIO),
            STATICGUIDOF(KSDATAFORMAT_SUBTYPE_PCM),
            STATICGUIDOF(KSDATAFORMAT_SPECIFIER_WAVEFORMATEX)
        },
        SCAM_MAX_CHANNELS,
        SCAM_MIN_BITS,
        SCAM_MAX_BITS,
        SCAM_MIN_SAMPLE_RATE,
        SCAM_MAX_SAMPLE_RATE
    }
};

static PKSDATARANGE ScamPinDataRanges[] = {
    reinterpret_cast<PKSDATARANGE>(&ScamAudioDataRanges[0]),
    reinterpret_cast<PKSDATARANGE>(&ScamAudioDataRanges[1])
};

static KSPIN_DESCRIPTOR_EX ScamWavePins[] = {
    // Pin 0: System Render Pin (Host -> Driver)
    {
        nullptr,
        nullptr,
        {
            0, nullptr, 0, nullptr,
            SIZEOF_ARRAY(ScamPinDataRanges),
            ScamPinDataRanges,
            KSPIN_DATAFLOW_IN,
            KSPIN_COMMUNICATION_SINK,
            &KSCATEGORY_AUDIO,
            nullptr,
            0
        },
        KSPIN_FLAG_DO_NOT_USE_STANDARD_TRANSPORT,
        1, 1, nullptr, nullptr
    },
    // Pin 1: Bridge / Capture Pin (Driver -> Host)
    {
        nullptr,
        nullptr,
        {
            0, nullptr, 0, nullptr,
            SIZEOF_ARRAY(ScamPinDataRanges),
            ScamPinDataRanges,
            KSPIN_DATAFLOW_OUT,
            KSPIN_COMMUNICATION_SINK,
            &KSCATEGORY_AUDIO,
            nullptr,
            0
        },
        KSPIN_FLAG_DO_NOT_USE_STANDARD_TRANSPORT,
        1, 1, nullptr, nullptr
    }
};

static PCCONNECTION_DESCRIPTOR ScamWaveConnections[] = {
    { PCFILTER_NODE, 0, PCFILTER_NODE, 1 }
};

static PCFILTER_DESCRIPTOR ScamWaveFilterDescriptor = {
    0,
    nullptr,
    sizeof(PCPIN_DESCRIPTOR),
    SIZEOF_ARRAY(ScamWavePins),
    reinterpret_cast<PPCPIN_DESCRIPTOR>(ScamWavePins),
    0, 0, nullptr,
    SIZEOF_ARRAY(ScamWaveConnections),
    ScamWaveConnections,
    0, nullptr
};

} // namespace

NTSTATUS CreateScamMiniportWaveRT(
    _Out_ PUNKNOWN* Unknown,
    _In_  REFCLSID,
    _In_opt_ PUNKNOWN UnknownOuter,
    _In_  POOL_TYPE PoolType,
    _In_  SCAM_VIRTUAL_ENDPOINT_ROLE Role) {
    auto* obj = new (PoolType, SCAM_POOL_TAG) ScamMiniportWaveRT(UnknownOuter, Role);
    if (!obj) return STATUS_INSUFFICIENT_RESOURCES;
    *Unknown = static_cast<PUNKNOWN>(static_cast<PMINIPORTWAVERT>(obj));
    (*Unknown)->AddRef();
    return STATUS_SUCCESS;
}

ScamMiniportWaveRT::ScamMiniportWaveRT(PUNKNOWN UnknownOuter, SCAM_VIRTUAL_ENDPOINT_ROLE Role)
    : CUnknown(UnknownOuter), role_(Role) {
}

ScamMiniportWaveRT::~ScamMiniportWaveRT() {
    pipe_.Cleanup();
    if (port_) {
        port_->Release();
        port_ = nullptr;
    }
}

STDMETHODIMP ScamMiniportWaveRT::NonDelegatingQueryInterface(_In_ REFIID Interface, _Out_ PVOID* Object) {
    if (IsEqualGUIDAligned(Interface, IID_IUnknown) || IsEqualGUIDAligned(Interface, IID_IMiniport) ||
        IsEqualGUIDAligned(Interface, IID_IMiniportWaveRT)) {
        *Object = static_cast<PMINIPORTWAVERT>(this);
        AddRef();
        return STATUS_SUCCESS;
    }
    return CUnknown::NonDelegatingQueryInterface(Interface, Object);
}

STDMETHODIMP ScamMiniportWaveRT::Init(_In_ PUNKNOWN, _In_ PRESOURCELIST, _In_ PPORTWAVERT Port) {
    if (!Port) return STATUS_INVALID_PARAMETER;
    port_ = Port;
    port_->AddRef();
    return pipe_.Initialize();
}

STDMETHODIMP ScamMiniportWaveRT::GetDescription(_Out_ PPCFILTER_DESCRIPTOR* Description) {
    *Description = &ScamWaveFilterDescriptor;
    return STATUS_SUCCESS;
}

STDMETHODIMP ScamMiniportWaveRT::DataRangeIntersection(
    _In_ ULONG,
    _In_ PKSDATARANGE,
    _In_ PKSDATARANGE,
    _In_ ULONG,
    _Out_writes_bytes_to_opt_(OutputBufferLength, *ResultantFormatLength) PVOID,
    _Out_ PULONG) {
    return STATUS_NOT_IMPLEMENTED;
}

STDMETHODIMP ScamMiniportWaveRT::GetDeviceDescription(_Out_ PDEVICE_DESCRIPTION DeviceDescription) {
    RtlZeroMemory(DeviceDescription, sizeof(DEVICE_DESCRIPTION));
    DeviceDescription->Master = TRUE;
    DeviceDescription->ScatterGather = TRUE;
    DeviceDescription->Dma32BitAddresses = TRUE;
    DeviceDescription->InterfaceType = Internal;
    DeviceDescription->MaximumLength = 0x10000;
    return STATUS_SUCCESS;
}

STDMETHODIMP ScamMiniportWaveRT::NewStream(
    _Out_ PMINIPORTWAVERTSTREAM* Stream,
    _In_ PPORTWAVERTSTREAM PortStream,
    _In_ ULONG,
    _In_ BOOLEAN Capture,
    _In_ PKSDATAFORMAT DataFormat) {
    if (!Stream || !PortStream || !DataFormat) return STATUS_INVALID_PARAMETER;
    auto* stream = new (NonPagedPoolNx, SCAM_POOL_TAG) ScamMiniportWaveRTStream(
        nullptr, this, PortStream, Capture, DataFormat);
    if (!stream) return STATUS_INSUFFICIENT_RESOURCES;

    *Stream = static_cast<PMINIPORTWAVERTSTREAM>(stream);
    (*Stream)->AddRef();
    return STATUS_SUCCESS;
}

ScamMiniportWaveRTStream::ScamMiniportWaveRTStream(
    PUNKNOWN UnknownOuter,
    ScamMiniportWaveRT* Miniport,
    PPORTWAVERTSTREAM PortStream,
    BOOLEAN Capture,
    PKSDATAFORMAT DataFormat)
    : CUnknown(UnknownOuter), miniport_(Miniport), portStream_(PortStream), capture_(Capture) {
    if (miniport_) miniport_->AddRef();
    if (portStream_) portStream_->AddRef();
    KeInitializeSpinLock(&eventLock_);
    KeInitializeTimer(&timer_);
    KeInitializeDpc(&dpc_, &ScamMiniportWaveRTStream::DpcRoutine, this);
    SetFormat(DataFormat);
}

ScamMiniportWaveRTStream::~ScamMiniportWaveRTStream() {
    SetState(KSSTATE_STOP);
    KeFlushQueuedDpcs();
    FreeAudioBuffer(dmaMdl_, dmaBufferSize_);
    if (portStream_) { portStream_->Release(); portStream_ = nullptr; }
    if (miniport_) { miniport_->Release(); miniport_ = nullptr; }
}

STDMETHODIMP ScamMiniportWaveRTStream::NonDelegatingQueryInterface(_In_ REFIID Interface, _Out_ PVOID* Object) {
    if (IsEqualGUIDAligned(Interface, IID_IUnknown) ||
        IsEqualGUIDAligned(Interface, IID_IMiniportWaveRTStream) ||
        IsEqualGUIDAligned(Interface, IID_IMiniportWaveRTStreamNotification)) {
        *Object = static_cast<PMINIPORTWAVERTSTREAMNOTIFICATION>(this);
        AddRef();
        return STATUS_SUCCESS;
    }
    return CUnknown::NonDelegatingQueryInterface(Interface, Object);
}

STDMETHODIMP ScamMiniportWaveRTStream::AllocateAudioBuffer(
    _In_ ULONG RequestedSize,
    _Out_ PMDL* AudioBufferMdl,
    _Out_ PULONG ActualSize,
    _Out_ PULONG OffsetFromFirstPage,
    _Out_ MEMORY_CACHING_TYPE* CacheType) {
    return AllocateBufferWithNotification(0, RequestedSize, AudioBufferMdl, ActualSize, OffsetFromFirstPage, CacheType);
}

STDMETHODIMP ScamMiniportWaveRTStream::AllocateBufferWithNotification(
    _In_ ULONG NotificationCount,
    _In_ ULONG RequestedSize,
    _Out_ PMDL* AudioBufferMdl,
    _Out_ PULONG ActualSize,
    _Out_ PULONG OffsetFromFirstPage,
    _Out_ MEMORY_CACHING_TYPE* CacheType) {
    if (!portStream_ || RequestedSize == 0) return STATUS_INVALID_PARAMETER;

    if (dmaMdl_ || dmaBuffer_) {
        FreeBufferWithNotification(dmaMdl_, dmaBufferSize_);
    }

    PHYSICAL_ADDRESS low{0};
    PHYSICAL_ADDRESS high{};
    high.QuadPart = -1;
    PHYSICAL_ADDRESS skip{0};

    PMDL mdl = portStream_->AllocatePagesForMdl(high, RequestedSize);
    if (!mdl) return STATUS_INSUFFICIENT_RESOURCES;

    PUCHAR mapped = static_cast<PUCHAR>(portStream_->MapAllocatedPages(mdl, MmCached));
    if (!mapped) {
        portStream_->FreePagesFromMdl(mdl);
        return STATUS_INSUFFICIENT_RESOURCES;
    }

    RtlZeroMemory(mapped, RequestedSize);
    dmaMdl_ = mdl;
    dmaBuffer_ = mapped;
    dmaBufferSize_ = RequestedSize;
    dmaOffset_ = 0;
    notificationCount_ = (NotificationCount > 0) ? NotificationCount : 2;
    currentBytePos_ = 0;
    totalBytesTransferred_ = 0;

    *AudioBufferMdl = mdl;
    *ActualSize = RequestedSize;
    *OffsetFromFirstPage = 0;
    *CacheType = MmCached;
    return STATUS_SUCCESS;
}

STDMETHODIMP_(VOID) ScamMiniportWaveRTStream::FreeAudioBuffer(_In_opt_ PMDL AudioBufferMdl, _In_ ULONG BufferSize) {
    FreeBufferWithNotification(AudioBufferMdl, BufferSize);
}

STDMETHODIMP_(VOID) ScamMiniportWaveRTStream::FreeBufferWithNotification(_In_opt_ PMDL, _In_ ULONG) {
    if (dmaBuffer_ && dmaMdl_ && portStream_) {
        portStream_->UnmapAllocatedPages(dmaBuffer_, dmaMdl_);
        portStream_->FreePagesFromMdl(dmaMdl_);
    }
    dmaBuffer_ = nullptr;
    dmaMdl_ = nullptr;
    dmaBufferSize_ = 0;
}

STDMETHODIMP ScamMiniportWaveRTStream::GetClockRegister(_Out_ PKSRTAUDIO_HWREGISTER) {
    return STATUS_NOT_IMPLEMENTED;
}

STDMETHODIMP ScamMiniportWaveRTStream::GetPositionRegister(_Out_ PKSRTAUDIO_HWREGISTER) {
    return STATUS_NOT_IMPLEMENTED;
}

STDMETHODIMP_(VOID) ScamMiniportWaveRTStream::GetHWLatency(_Out_ PKSRTAUDIO_HWLATENCY HwLatency) {
    HwLatency->FifoSize = 0;
    HwLatency->ChipsetDelay = 0;
    HwLatency->CodecDelay = 0;
}

STDMETHODIMP ScamMiniportWaveRTStream::GetPosition(_Out_ PKSAUDIO_POSITION Position) {
    if (!Position) return STATUS_INVALID_PARAMETER;
    const ULONG pos = (dmaBufferSize_ > 0) ? (currentBytePos_ % dmaBufferSize_) : 0;
    Position->PlayOffset = pos;
    Position->WriteOffset = pos;
    return STATUS_SUCCESS;
}

STDMETHODIMP ScamMiniportWaveRTStream::SetFormat(_In_ PKSDATAFORMAT DataFormat) {
    if (!DataFormat) return STATUS_INVALID_PARAMETER;
    if (DataFormat->FormatSize >= sizeof(KSDATAFORMAT_WAVEFORMATEX)) {
        const auto* wf = reinterpret_cast<const KSDATAFORMAT_WAVEFORMATEX*>(DataFormat);
        if (wf->WaveFormatEx.nAvgBytesPerSec > 0) {
            bytesPerSecond_ = wf->WaveFormatEx.nAvgBytesPerSec;
        }
        if (wf->WaveFormatEx.nBlockAlign > 0) {
            blockAlign_ = wf->WaveFormatEx.nBlockAlign;
        }
    }
    return STATUS_SUCCESS;
}

STDMETHODIMP ScamMiniportWaveRTStream::RegisterNotificationEvent(_In_ PKEVENT NotificationEvent) {
    KIRQL oldIrql;
    KeAcquireSpinLock(&eventLock_, &oldIrql);
    if (eventCount_ < 4) {
        registeredEvents_[eventCount_++] = NotificationEvent;
    }
    KeReleaseSpinLock(&eventLock_, oldIrql);
    return STATUS_SUCCESS;
}

STDMETHODIMP ScamMiniportWaveRTStream::UnregisterNotificationEvent(_In_ PKEVENT NotificationEvent) {
    KIRQL oldIrql;
    KeAcquireSpinLock(&eventLock_, &oldIrql);
    for (ULONG i = 0; i < eventCount_; ++i) {
        if (registeredEvents_[i] == NotificationEvent) {
            registeredEvents_[i] = registeredEvents_[--eventCount_];
            break;
        }
    }
    KeReleaseSpinLock(&eventLock_, oldIrql);
    return STATUS_SUCCESS;
}

STDMETHODIMP ScamMiniportWaveRTStream::SetState(_In_ KSSTATE State) {
    if (state_ == State) return STATUS_SUCCESS;

    if (State == KSSTATE_RUN) {
        if (!capture_ && miniport_) {
            miniport_->Pipe().RegisterProducer();
        }
        LARGE_INTEGER due{};
        due.QuadPart = -50000LL; // 5 ms high-resolution WaveRT tick
        KeSetTimerEx(&timer_, due, 5, &dpc_);
    } else if (state_ == KSSTATE_RUN) {
        KeCancelTimer(&timer_);
        if (!capture_ && miniport_) {
            miniport_->Pipe().UnregisterProducer();
        }
    }

    if (State == KSSTATE_STOP) {
        currentBytePos_ = 0;
        totalBytesTransferred_ = 0;
    }

    state_ = State;
    return STATUS_SUCCESS;
}

VOID ScamMiniportWaveRTStream::DpcRoutine(PKDPC, PVOID DeferredContext, PVOID, PVOID) {
    auto* self = static_cast<ScamMiniportWaveRTStream*>(DeferredContext);
    if (self) {
        self->ProcessTimerTick();
    }
}

void ScamMiniportWaveRTStream::ProcessTimerTick() {
    if (!dmaBuffer_ || dmaBufferSize_ == 0 || !miniport_) return;

    // 5 ms chunk in bytes, aligned cleanly to nBlockAlign
    const ULONG align = (blockAlign_ > 0) ? blockAlign_ : 8;
    ULONG stepBytes = (bytesPerSecond_ * 5) / 1000;
    stepBytes = (stepBytes / align) * align;
    if (stepBytes == 0) stepBytes = align;
    if (stepBytes > dmaBufferSize_) stepBytes = (dmaBufferSize_ / align) * align;
    if (stepBytes == 0) return;

    const ULONG first = min(stepBytes, dmaBufferSize_ - currentBytePos_);
    const ULONG second = stepBytes - first;

    if (!capture_) {
        // Render stream: copy host-written PCM from WaveRT DMA buffer into kernel loopback pipe
        miniport_->Pipe().Write(dmaBuffer_ + currentBytePos_, first);
        if (second > 0) miniport_->Pipe().Write(dmaBuffer_, second);
    } else {
        // Capture stream: pull PCM from kernel loopback pipe into WaveRT DMA buffer for host/apps
        miniport_->Pipe().ReadOrSilence(dmaBuffer_ + currentBytePos_, first);
        if (second > 0) miniport_->Pipe().ReadOrSilence(dmaBuffer_, second);
    }

    currentBytePos_ = (currentBytePos_ + stepBytes) % dmaBufferSize_;
    totalBytesTransferred_ += stepBytes;

    KIRQL oldIrql;
    KeAcquireSpinLock(&eventLock_, &oldIrql);
    for (ULONG i = 0; i < eventCount_; ++i) {
        if (registeredEvents_[i]) {
            KeSetEvent(registeredEvents_[i], 0, FALSE);
        }
    }
    KeReleaseSpinLock(&eventLock_, oldIrql);
}
