#pragma once

#include <cstddef>
#include <cstdint>
#include <vector>

namespace scam::audio {

struct PeakLevels {
    float left{0.0f};
    float right{0.0f};
};

class AudioConverter {
public:
    void Configure(uint32_t inputSampleRate,
                   uint16_t inputChannels,
                   uint32_t outputSampleRate,
                   uint16_t outputChannels,
                   std::size_t maxInputFrames);

    bool IsNativeBypass() const noexcept { return nativeBypass_; }
    bool IsResamplingActive() const noexcept { return resamplingActive_; }
    uint32_t InputSampleRate() const noexcept { return inputRate_; }
    uint32_t OutputSampleRate() const noexcept { return outputRate_; }
    uint16_t InputChannels() const noexcept { return inputChannels_; }
    uint16_t OutputChannels() const noexcept { return outputChannels_; }

    const float* Process(const float* inputInterleaved,
                         std::size_t inputFrames,
                         std::size_t& outFrames) noexcept;

    static PeakLevels MeasurePeaks(const float* interleaved,
                                   std::size_t frameCount,
                                   uint16_t channels) noexcept;

    static void ConvertPcmToFloat(const uint8_t* srcBytes,
                                  std::size_t frameCount,
                                  uint16_t channels,
                                  uint16_t bitsPerSample,
                                  bool isFloat,
                                  float* dstFloat) noexcept;

    static void ConvertFloatToPcm(const float* srcFloat,
                                  std::size_t frameCount,
                                  uint16_t channels,
                                  uint16_t bitsPerSample,
                                  bool isFloat,
                                  uint8_t* dstBytes) noexcept;

private:
    static float CubicHermite(float y0, float y1, float y2, float y3, double mu) noexcept;

    uint32_t inputRate_{48000};
    uint32_t outputRate_{48000};
    uint16_t inputChannels_{2};
    uint16_t outputChannels_{2};

    bool nativeBypass_{true};
    bool resamplingActive_{false};

    double stepRatio_{1.0};
    double phase_{0.0};

    std::size_t maxInputFrames_{0};
    std::size_t maxOutputFrames_{0};

    std::vector<float> channelMappedBuffer_;
    std::vector<float> outputBuffer_;
    std::vector<float> historyFrames_;
    std::size_t fadeFramesRemaining_{0};
    std::size_t fadeTotalFrames_{0};
};

} // namespace scam::audio
