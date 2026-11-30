#include "latency_tracker.h"

#include <algorithm>

namespace scam::audio {

float LatencyTracker::EstimateBluetoothCodecLatencyMs(ScamTransportKind kind) noexcept {
    switch (kind) {
        case SCAM_TRANSPORT_BLUETOOTH_A2DP:
            return 45.0f;
        case SCAM_TRANSPORT_A2DP_SINK_LOOPBACK:
            return 55.0f;
        case SCAM_TRANSPORT_BLUETOOTH_HFP:
            return 28.0f;
        case SCAM_TRANSPORT_VIRTUAL_SCAM_INPUT:
        case SCAM_TRANSPORT_VIRTUAL_SCAM_OUTPUT:
        case SCAM_TRANSPORT_PHYSICAL:
        default:
            return 0.0f;
    }
}

LatencyBreakdown LatencyTracker::Compute(float captureStreamLatencyMs,
                                         float renderStreamLatencyMs,
                                         uint32_t bufferedFrames,
                                         uint32_t sampleRate,
                                         ScamTransportKind inputKind,
                                         ScamTransportKind outputKind) noexcept {
    LatencyBreakdown out{};
    const uint32_t safeRate = std::max<uint32_t>(8000, sampleRate);

    out.measuredBufferLatencyMs =
        (static_cast<float>(bufferedFrames) * 1000.0f) / static_cast<float>(safeRate);

    out.measuredEngineLatencyMs =
        std::max(0.0f, captureStreamLatencyMs) +
        std::max(0.0f, renderStreamLatencyMs) +
        out.measuredBufferLatencyMs;

    out.estimatedBluetoothLatencyMs =
        EstimateBluetoothCodecLatencyMs(inputKind) +
        EstimateBluetoothCodecLatencyMs(outputKind);

    return out;
}

} // namespace scam::audio
