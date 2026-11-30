#pragma once

#include "scam_audio_types.h"
#include <cstdint>

namespace scam::audio {

struct LatencyBreakdown {
    float measuredEngineLatencyMs{0.0f};
    float measuredBufferLatencyMs{0.0f};
    float estimatedBluetoothLatencyMs{0.0f};
};

class LatencyTracker {
public:
    static LatencyBreakdown Compute(float captureStreamLatencyMs,
                                    float renderStreamLatencyMs,
                                    uint32_t bufferedFrames,
                                    uint32_t sampleRate,
                                    ScamTransportKind inputKind,
                                    ScamTransportKind outputKind) noexcept;

    static float EstimateBluetoothCodecLatencyMs(ScamTransportKind kind) noexcept;
};

} // namespace scam::audio
