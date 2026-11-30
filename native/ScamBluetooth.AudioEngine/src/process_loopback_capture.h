#pragma once

#include <audioclient.h>
#include <mmdeviceapi.h>
#include <wrl/client.h>
#include <cstdint>

namespace scam::audio {

/// Activates an isolated WASAPI loopback IAudioClient targeting only a specific process tree
/// (Windows 10 Build 20438+ / Windows 11 VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK).
/// Used to capture ScamBluetooth Speaker (AudioPlaybackConnection) cleanly without system sound leakage.
HRESULT ActivateProcessLoopbackAudioClient(uint32_t targetProcessId,
                                           bool includeProcessTree,
                                           IAudioClient** outAudioClient);

} // namespace scam::audio
