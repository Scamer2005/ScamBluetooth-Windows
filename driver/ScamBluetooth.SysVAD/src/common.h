#pragma once

#include <ntddk.h>
#ifdef SCAM_DEFINE_GUIDS
#include <initguid.h>
#endif
#include <portcls.h>
#include <stdunk.h>
#include <ks.h>
#include <ksmedia.h>

#define SCAM_POOL_TAG 'maCS'

// Identifies which virtual audio bridge pair a WaveRT miniport belongs to:
// - ScamInputEndpoint:  Render Endpoint ("ScamBluetooth Input") + paired internal capture bridge for ScamBluetooth Engine
// - ScamOutputEndpoint: Capture Endpoint ("ScamBluetooth Output") + paired internal render bridge fed by ScamBluetooth Engine
enum SCAM_VIRTUAL_ENDPOINT_ROLE {
    ScamRoleInputDevice  = 0,
    ScamRoleOutputDevice = 1
};

// {6A984A01-9A01-4D88-9012-77A81C001001}
DEFINE_GUID(SCAM_COMPONENT_INPUT_GUID,
    0x6a984a01, 0x9a01, 0x4d88, 0x90, 0x12, 0x77, 0xa8, 0x1c, 0x00, 0x10, 0x01);

// {6A984A01-9A01-4D88-9012-77A81C001002}
DEFINE_GUID(SCAM_COMPONENT_OUTPUT_GUID,
    0x6a984a01, 0x9a01, 0x4d88, 0x90, 0x12, 0x77, 0xa8, 0x1c, 0x00, 0x10, 0x02);

// Supported PCM / Float bounds for WaveRT data ranges
constexpr ULONG SCAM_MIN_SAMPLE_RATE = 44100;
constexpr ULONG SCAM_MAX_SAMPLE_RATE = 96000;
constexpr ULONG SCAM_MAX_CHANNELS    = 2;
constexpr ULONG SCAM_MIN_BITS        = 16;
constexpr ULONG SCAM_MAX_BITS        = 32;

NTSTATUS CreateScamMiniportWaveRT(
    _Out_ PUNKNOWN* Unknown,
    _In_  REFCLSID  ClassId,
    _In_opt_ PUNKNOWN UnknownOuter,
    _In_  POOL_TYPE PoolType,
    _In_  SCAM_VIRTUAL_ENDPOINT_ROLE Role);

NTSTATUS CreateScamMiniportTopology(
    _Out_ PUNKNOWN* Unknown,
    _In_  REFCLSID  ClassId,
    _In_opt_ PUNKNOWN UnknownOuter,
    _In_  POOL_TYPE PoolType,
    _In_  SCAM_VIRTUAL_ENDPOINT_ROLE Role);
