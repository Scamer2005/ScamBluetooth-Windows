#include "common.h"

namespace {

static PCPIN_DESCRIPTOR ScamTopoPins[] = {
    {
        0, 0, 0, nullptr,
        {
            0, nullptr, 0, nullptr, 0, nullptr,
            KSPIN_DATAFLOW_IN,
            KSPIN_COMMUNICATION_NONE,
            &KSCATEGORY_AUDIO,
            nullptr, 0
        }
    },
    {
        0, 0, 0, nullptr,
        {
            0, nullptr, 0, nullptr, 0, nullptr,
            KSPIN_DATAFLOW_OUT,
            KSPIN_COMMUNICATION_NONE,
            &KSNODETYPE_SPEAKER,
            nullptr, 0
        }
    }
};

static PCCONNECTION_DESCRIPTOR ScamTopoConnections[] = {
    { PCFILTER_NODE, 0, PCFILTER_NODE, 1 }
};

static PCFILTER_DESCRIPTOR ScamTopoFilterDescriptor = {
    0, nullptr,
    sizeof(PCPIN_DESCRIPTOR),
    SIZEOF_ARRAY(ScamTopoPins),
    ScamTopoPins,
    0, 0, nullptr,
    SIZEOF_ARRAY(ScamTopoConnections),
    ScamTopoConnections,
    0, nullptr
};

class ScamMiniportTopology final : public IMiniportTopology, public CUnknown {
public:
    DECLARE_STD_UNKNOWN();
    explicit ScamMiniportTopology(PUNKNOWN UnknownOuter, SCAM_VIRTUAL_ENDPOINT_ROLE Role)
        : CUnknown(UnknownOuter), role_(Role) {}
    ~ScamMiniportTopology() override = default;

    STDMETHODIMP Init(_In_ PUNKNOWN, _In_ PRESOURCELIST, _In_ PPORTTOPOLOGY) override {
        return STATUS_SUCCESS;
    }

    STDMETHODIMP GetDescription(_Out_ PPCFILTER_DESCRIPTOR* Description) override {
        *Description = &ScamTopoFilterDescriptor;
        return STATUS_SUCCESS;
    }

    STDMETHODIMP_(NTSTATUS) DataRangeIntersection(
        _In_        ULONG           PinId,
        _In_        PKSDATARANGE    DataRange,
        _In_        PKSDATARANGE    MatchingDataRange,
        _In_        ULONG           OutputBufferLength,
        _Out_writes_bytes_to_opt_(OutputBufferLength, *ResultantFormatLength)
                    PVOID           ResultantFormat,
        _Out_       PULONG          ResultantFormatLength
    ) override {
        UNREFERENCED_PARAMETER(PinId);
        UNREFERENCED_PARAMETER(DataRange);
        UNREFERENCED_PARAMETER(MatchingDataRange);
        UNREFERENCED_PARAMETER(OutputBufferLength);
        UNREFERENCED_PARAMETER(ResultantFormat);
        UNREFERENCED_PARAMETER(ResultantFormatLength);
        return STATUS_NOT_IMPLEMENTED;
    }

private:
    SCAM_VIRTUAL_ENDPOINT_ROLE role_;
};

STDMETHODIMP ScamMiniportTopology::NonDelegatingQueryInterface(_In_ REFIID Interface, _Out_ PVOID* Object) {
    if (IsEqualGUIDAligned(Interface, IID_IUnknown) || IsEqualGUIDAligned(Interface, IID_IMiniport) ||
        IsEqualGUIDAligned(Interface, IID_IMiniportTopology)) {
        *Object = static_cast<PMINIPORTTOPOLOGY>(this);
        AddRef();
        return STATUS_SUCCESS;
    }
    return CUnknown::NonDelegatingQueryInterface(Interface, Object);
}

} // namespace

NTSTATUS CreateScamMiniportTopology(
    _Out_ PUNKNOWN* Unknown,
    _In_  REFCLSID,
    _In_opt_ PUNKNOWN UnknownOuter,
    _In_  POOL_TYPE PoolType,
    _In_  SCAM_VIRTUAL_ENDPOINT_ROLE Role) {
    auto* obj = new (PoolType, SCAM_POOL_TAG) ScamMiniportTopology(UnknownOuter, Role);
    if (!obj) return STATUS_INSUFFICIENT_RESOURCES;
    *Unknown = static_cast<PUNKNOWN>(static_cast<PMINIPORTTOPOLOGY>(obj));
    (*Unknown)->AddRef();
    return STATUS_SUCCESS;
}
