#include "audio_converter.h"

#include <algorithm>
#include <cmath>
#include <cstring>

namespace scam::audio {

void AudioConverter::Configure(uint32_t inputSampleRate,
                               uint16_t inputChannels,
                               uint32_t outputSampleRate,
                               uint16_t outputChannels,
                               std::size_t maxInputFrames) {
    inputRate_ = std::max<uint32_t>(8000, inputSampleRate);
    outputRate_ = std::max<uint32_t>(8000, outputSampleRate);
    inputChannels_ = std::max<uint16_t>(1, inputChannels);
    outputChannels_ = std::max<uint16_t>(1, outputChannels);
    maxInputFrames_ = std::max<std::size_t>(64, maxInputFrames);

    resamplingActive_ = (inputRate_ != outputRate_);
    nativeBypass_ = (!resamplingActive_) && (inputChannels_ == outputChannels_);

    stepRatio_ = static_cast<double>(inputRate_) / static_cast<double>(outputRate_);
    phase_ = 0.0;

    const double maxUpRatio = static_cast<double>(outputRate_) / static_cast<double>(inputRate_);
    maxOutputFrames_ = static_cast<std::size_t>(std::ceil(static_cast<double>(maxInputFrames_) * std::max(1.0, maxUpRatio))) + 64;

    channelMappedBuffer_.assign((maxInputFrames_ + 4) * outputChannels_, 0.0f);
    outputBuffer_.assign(maxOutputFrames_ * outputChannels_, 0.0f);
    historyFrames_.assign(4 * outputChannels_, 0.0f);

    fadeTotalFrames_ = std::max<std::size_t>(16, (outputRate_ * 3) / 1000);
    fadeFramesRemaining_ = fadeTotalFrames_;
}

float AudioConverter::CubicHermite(float y0, float y1, float y2, float y3, double mu) noexcept {
    const float t = static_cast<float>(mu);
    const float c0 = y1;
    const float c1 = 0.5f * (y2 - y0);
    const float c2 = y0 - 2.5f * y1 + 2.0f * y2 - 0.5f * y3;
    const float c3 = 0.5f * (y3 - y0) + 1.5f * (y1 - y2);
    return ((c3 * t + c2) * t + c1) * t + c0;
}

const float* AudioConverter::Process(const float* inputInterleaved,
                                     std::size_t inputFrames,
                                     std::size_t& outFrames) noexcept {
    if (inputInterleaved == nullptr || inputFrames == 0) {
        outFrames = 0;
        return outputBuffer_.data();
    }

    const std::size_t clampedInputFrames = std::min(inputFrames, maxInputFrames_);

    if (nativeBypass_ && fadeFramesRemaining_ == 0) {
        outFrames = clampedInputFrames;
        return inputInterleaved;
    }

    std::memcpy(channelMappedBuffer_.data(),
                historyFrames_.data(),
                4 * outputChannels_ * sizeof(float));

    float* mapped = channelMappedBuffer_.data() + (4 * outputChannels_);

    if (inputChannels_ == outputChannels_) {
        std::memcpy(mapped, inputInterleaved, clampedInputFrames * outputChannels_ * sizeof(float));
    } else if (inputChannels_ == 1 && outputChannels_ >= 2) {
        for (std::size_t f = 0; f < clampedInputFrames; ++f) {
            const float s = inputInterleaved[f];
            float* dst = mapped + f * outputChannels_;
            dst[0] = s;
            dst[1] = s;
            for (uint16_t ch = 2; ch < outputChannels_; ++ch) {
                dst[ch] = 0.0f;
            }
        }
    } else if (inputChannels_ >= 2 && outputChannels_ == 1) {
        for (std::size_t f = 0; f < clampedInputFrames; ++f) {
            const float* src = inputInterleaved + f * inputChannels_;
            mapped[f] = 0.5f * (src[0] + src[1]);
        }
    } else {
        const uint16_t common = std::min(inputChannels_, outputChannels_);
        for (std::size_t f = 0; f < clampedInputFrames; ++f) {
            const float* src = inputInterleaved + f * inputChannels_;
            float* dst = mapped + f * outputChannels_;
            for (uint16_t ch = 0; ch < common; ++ch) {
                dst[ch] = src[ch];
            }
            for (uint16_t ch = common; ch < outputChannels_; ++ch) {
                dst[ch] = 0.0f;
            }
        }
    }

    std::size_t produced = 0;
    if (!resamplingActive_) {
        std::memcpy(outputBuffer_.data(), mapped, clampedInputFrames * outputChannels_ * sizeof(float));
        produced = clampedInputFrames;
    } else {
        const double maxSourcePos = static_cast<double>(clampedInputFrames);
        while (phase_ < maxSourcePos && produced < maxOutputFrames_) {
            const std::size_t idx = static_cast<std::size_t>(phase_);
            const double mu = phase_ - static_cast<double>(idx);

            const std::size_t base = idx;
            const std::size_t i0 = base;
            const std::size_t i1 = base + 1;
            const std::size_t i2 = std::min(base + 2, clampedInputFrames + 3);
            const std::size_t i3 = std::min(base + 3, clampedInputFrames + 3);

            float* dst = outputBuffer_.data() + produced * outputChannels_;
            const float* f0 = channelMappedBuffer_.data() + i0 * outputChannels_;
            const float* f1 = channelMappedBuffer_.data() + i1 * outputChannels_;
            const float* f2 = channelMappedBuffer_.data() + i2 * outputChannels_;
            const float* f3 = channelMappedBuffer_.data() + i3 * outputChannels_;

            for (uint16_t ch = 0; ch < outputChannels_; ++ch) {
                dst[ch] = CubicHermite(f0[ch], f1[ch], f2[ch], f3[ch], mu);
            }

            ++produced;
            phase_ += stepRatio_;
        }
        phase_ -= maxSourcePos;
        if (phase_ < 0.0) {
            phase_ = 0.0;
        }
    }

    const std::size_t totalAvailable = 4 + clampedInputFrames;
    const float* tailStart = channelMappedBuffer_.data() + (totalAvailable - 4) * outputChannels_;
    std::memcpy(historyFrames_.data(), tailStart, 4 * outputChannels_ * sizeof(float));

    if (fadeFramesRemaining_ > 0 && produced > 0) {
        const std::size_t toFade = std::min(fadeFramesRemaining_, produced);
        for (std::size_t f = 0; f < toFade; ++f) {
            const std::size_t elapsed = (fadeTotalFrames_ - fadeFramesRemaining_) + f;
            const float gain = static_cast<float>(elapsed) / static_cast<float>(fadeTotalFrames_);
            float* dst = outputBuffer_.data() + f * outputChannels_;
            for (uint16_t ch = 0; ch < outputChannels_; ++ch) {
                dst[ch] *= gain;
            }
        }
        fadeFramesRemaining_ -= toFade;
    }

    outFrames = produced;
    return outputBuffer_.data();
}

PeakLevels AudioConverter::MeasurePeaks(const float* interleaved,
                                        std::size_t frameCount,
                                        uint16_t channels) noexcept {
    PeakLevels peaks{};
    if (interleaved == nullptr || frameCount == 0 || channels == 0) {
        return peaks;
    }
    if (channels == 1) {
        float maxVal = 0.0f;
        for (std::size_t i = 0; i < frameCount; ++i) {
            const float a = std::fabs(interleaved[i]);
            if (a > maxVal) maxVal = a;
        }
        peaks.left = maxVal;
        peaks.right = maxVal;
    } else {
        float maxL = 0.0f;
        float maxR = 0.0f;
        for (std::size_t i = 0; i < frameCount; ++i) {
            const float* frame = interleaved + i * channels;
            const float l = std::fabs(frame[0]);
            const float r = std::fabs(frame[1]);
            if (l > maxL) maxL = l;
            if (r > maxR) maxR = r;
        }
        peaks.left = maxL;
        peaks.right = maxR;
    }
    return peaks;
}

void AudioConverter::ConvertPcmToFloat(const uint8_t* srcBytes,
                                       std::size_t frameCount,
                                       uint16_t channels,
                                       uint16_t bitsPerSample,
                                       bool isFloat,
                                       float* dstFloat) noexcept {
    const std::size_t totalSamples = frameCount * channels;
    if (totalSamples == 0 || srcBytes == nullptr || dstFloat == nullptr) {
        return;
    }

    if (isFloat && bitsPerSample == 32) {
        std::memcpy(dstFloat, srcBytes, totalSamples * sizeof(float));
        return;
    }

    if (!isFloat && bitsPerSample == 16) {
        const auto* src16 = reinterpret_cast<const int16_t*>(srcBytes);
        constexpr float kInv32768 = 1.0f / 32768.0f;
        for (std::size_t i = 0; i < totalSamples; ++i) {
            dstFloat[i] = static_cast<float>(src16[i]) * kInv32768;
        }
        return;
    }

    if (!isFloat && bitsPerSample == 24) {
        constexpr float kInv8388608 = 1.0f / 8388608.0f;
        for (std::size_t i = 0; i < totalSamples; ++i) {
            const uint8_t* p = srcBytes + i * 3;
            int32_t v = (static_cast<int32_t>(p[0])) |
                        (static_cast<int32_t>(p[1]) << 8) |
                        (static_cast<int32_t>(static_cast<int8_t>(p[2])) << 16);
            dstFloat[i] = static_cast<float>(v) * kInv8388608;
        }
        return;
    }

    if (!isFloat && bitsPerSample == 32) {
        const auto* src32 = reinterpret_cast<const int32_t*>(srcBytes);
        constexpr double kInv2147483648 = 1.0 / 2147483648.0;
        for (std::size_t i = 0; i < totalSamples; ++i) {
            dstFloat[i] = static_cast<float>(static_cast<double>(src32[i]) * kInv2147483648);
        }
        return;
    }

    std::memset(dstFloat, 0, totalSamples * sizeof(float));
}

void AudioConverter::ConvertFloatToPcm(const float* srcFloat,
                                       std::size_t frameCount,
                                       uint16_t channels,
                                       uint16_t bitsPerSample,
                                       bool isFloat,
                                       uint8_t* dstBytes) noexcept {
    const std::size_t totalSamples = frameCount * channels;
    if (totalSamples == 0 || srcFloat == nullptr || dstBytes == nullptr) {
        return;
    }

    if (isFloat && bitsPerSample == 32) {
        std::memcpy(dstBytes, srcFloat, totalSamples * sizeof(float));
        return;
    }

    if (!isFloat && bitsPerSample == 16) {
        auto* dst16 = reinterpret_cast<int16_t*>(dstBytes);
        for (std::size_t i = 0; i < totalSamples; ++i) {
            const float clamped = std::clamp(srcFloat[i], -1.0f, 1.0f);
            dst16[i] = static_cast<int16_t>(std::lrintf(clamped * 32767.0f));
        }
        return;
    }

    if (!isFloat && bitsPerSample == 24) {
        for (std::size_t i = 0; i < totalSamples; ++i) {
            const float clamped = std::clamp(srcFloat[i], -1.0f, 1.0f);
            const int32_t v = static_cast<int32_t>(std::lrint(static_cast<double>(clamped) * 8388607.0));
            uint8_t* p = dstBytes + i * 3;
            p[0] = static_cast<uint8_t>(v & 0xFF);
            p[1] = static_cast<uint8_t>((v >> 8) & 0xFF);
            p[2] = static_cast<uint8_t>((v >> 16) & 0xFF);
        }
        return;
    }

    if (!isFloat && bitsPerSample == 32) {
        auto* dst32 = reinterpret_cast<int32_t*>(dstBytes);
        for (std::size_t i = 0; i < totalSamples; ++i) {
            const float clamped = std::clamp(srcFloat[i], -1.0f, 1.0f);
            dst32[i] = static_cast<int32_t>(std::llround(static_cast<double>(clamped) * 2147483647.0));
        }
        return;
    }

    std::memset(dstBytes, 0, totalSamples * (bitsPerSample / 8));
}

} // namespace scam::audio
