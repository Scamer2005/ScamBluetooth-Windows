#include "lockfree_ring_buffer.h"
#include "audio_converter.h"
#include "latency_tracker.h"

#include <atomic>
#include <cassert>
#include <cmath>
#include <cstdint>
#include <iostream>
#include <thread>
#include <vector>

using namespace scam::audio;

namespace {

void TestLockFreeRingBufferSingleThread() {
    LockFreeRingBuffer rb;
    rb.Resize(512);
    assert(rb.Capacity() >= 512);

    std::vector<float> in(300);
    for (std::size_t i = 0; i < in.size(); ++i) in[i] = static_cast<float>(i + 1);

    assert(rb.Push(in.data(), in.size()) == 300);
    assert(rb.AvailableRead() == 300);

    std::vector<float> out(200, -1.0f);
    assert(rb.PopOrSilence(out.data(), 200) == 200);
    for (std::size_t i = 0; i < 200; ++i) {
        assert(std::fabs(out[i] - static_cast<float>(i + 1)) < 1e-6f);
    }

    // Push across wraparound boundary
    assert(rb.Push(in.data(), 300) == 300);
    assert(rb.AvailableRead() == 400);

    // Trim excess latency down to 128 samples
    std::size_t trimmed = rb.TrimToMaxSamples(128);
    assert(trimmed == 272);
    assert(rb.AvailableRead() == 128);

    // Pop more than available -> remaining filled with silence and underrun incremented
    std::vector<float> under(256, 99.0f);
    std::size_t readCount = rb.PopOrSilence(under.data(), 256);
    assert(readCount == 128);
    assert(rb.Underruns() == 1);
    for (std::size_t i = 128; i < 256; ++i) {
        assert(under[i] == 0.0f);
    }

    std::cout << "[PASS] TestLockFreeRingBufferSingleThread\n";
}

void TestLockFreeRingBufferConcurrentStress() {
    LockFreeRingBuffer rb;
    rb.Resize(8192);

    constexpr std::size_t kTotalSamples = 2'000'000;
    constexpr std::size_t kChunk = 256;

    std::atomic<bool> producerDone{false};
    std::atomic<bool> mismatch{false};
    std::size_t verifiedCount = 0;

    std::thread producer([&]() {
        std::vector<float> chunk(kChunk);
        std::size_t produced = 0;
        while (produced < kTotalSamples) {
            const std::size_t n = std::min(kChunk, kTotalSamples - produced);
            for (std::size_t i = 0; i < n; ++i) {
                chunk[i] = static_cast<float>((produced + i) % 10000);
            }
            std::size_t offset = 0;
            while (offset < n) {
                const std::size_t pushed = rb.Push(chunk.data() + offset, n - offset);
                offset += pushed;
                if (pushed == 0) std::this_thread::yield();
            }
            produced += n;
        }
        producerDone.store(true, std::memory_order_release);
    });

    std::thread consumer([&]() {
        std::vector<float> out(kChunk);
        std::size_t consumed = 0;
        while (consumed < kTotalSamples) {
            const std::size_t avail = rb.AvailableRead();
            if (avail == 0) {
                if (producerDone.load(std::memory_order_acquire) && rb.AvailableRead() == 0) break;
                std::this_thread::yield();
                continue;
            }
            const std::size_t toPop = std::min({ avail, kChunk, kTotalSamples - consumed });
            const std::size_t got = rb.PopOrSilence(out.data(), toPop);
            for (std::size_t i = 0; i < got; ++i) {
                const float expected = static_cast<float>((consumed + i) % 10000);
                if (std::fabs(out[i] - expected) > 1e-4f) {
                    mismatch.store(true, std::memory_order_relaxed);
                    break;
                }
            }
            consumed += got;
        }
        verifiedCount = consumed;
    });

    producer.join();
    consumer.join();

    assert(!mismatch.load());
    assert(verifiedCount == kTotalSamples);
    std::cout << "[PASS] TestLockFreeRingBufferConcurrentStress (" << verifiedCount << " samples)\n";
}

void TestAudioConverterNativeBypass() {
    AudioConverter conv;
    conv.Configure(48000, 2, 48000, 2, 512);
    assert(conv.IsNativeBypass());
    assert(!conv.IsResamplingActive());

    std::vector<float> block(256 * 2, 0.5f);
    std::size_t outFrames = 0;

    // First block applies short 3ms click-free fade-in (144 frames at 48kHz)
    const float* p1 = conv.Process(block.data(), 256, outFrames);
    assert(outFrames == 256);
    assert(p1 != nullptr);
    assert(p1[0] == 0.0f);
    assert(std::fabs(p1[255 * 2] - 0.5f) < 1e-4f);

    // Subsequent block enters true zero-copy native bypass
    const float* p2 = conv.Process(block.data(), 256, outFrames);
    assert(outFrames == 256);
    assert(p2 == block.data());

    std::cout << "[PASS] TestAudioConverterNativeBypass\n";
}

void TestAudioConverterResampling() {
    // 1. 16 kHz Mono (HFP) -> 48 kHz Stereo
    AudioConverter conv;
    conv.Configure(16000, 1, 48000, 2, 1024);
    assert(!conv.IsNativeBypass());
    assert(conv.IsResamplingActive());

    constexpr double kPi = 3.14159265358979323846;
    std::size_t totalOutFrames = 0;
    float maxObserved = 0.0f;

    for (int blk = 0; blk < 10; ++blk) {
        std::vector<float> monoIn(320);
        for (std::size_t i = 0; i < monoIn.size(); ++i) {
            const std::size_t sampleIdx = static_cast<std::size_t>(blk) * 320 + i;
            monoIn[i] = 0.5f * static_cast<float>(std::sin(2.0 * kPi * 1000.0 * sampleIdx / 16000.0));
        }
        std::size_t outFrames = 0;
        const float* stereoOut = conv.Process(monoIn.data(), monoIn.size(), outFrames);
        totalOutFrames += outFrames;
        for (std::size_t f = 0; f < outFrames; ++f) {
            assert(std::fabs(stereoOut[f * 2] - stereoOut[f * 2 + 1]) < 1e-5f);
            maxObserved = std::max(maxObserved, std::fabs(stereoOut[f * 2]));
        }
    }

    // 3200 input frames at 16kHz -> ~9600 output frames at 48kHz
    assert(totalOutFrames >= 9590 && totalOutFrames <= 9610);
    assert(maxObserved > 0.4f && maxObserved < 0.65f);

    // 2. 44.1 kHz Stereo -> 48 kHz Stereo
    AudioConverter conv441;
    conv441.Configure(44100, 2, 48000, 2, 1024);
    std::size_t out441Total = 0;
    std::vector<float> stereo441(441 * 2, 0.25f);
    for (int i = 0; i < 10; ++i) {
        std::size_t outF = 0;
        conv441.Process(stereo441.data(), 441, outF);
        out441Total += outF;
    }
    // 4410 frames @ 44.1kHz (100 ms) -> ~4800 frames @ 48kHz
    assert(out441Total >= 4795 && out441Total <= 4805);

    std::cout << "[PASS] TestAudioConverterResampling\n";
}

void TestPcmConversionsAndPeaks() {
    std::vector<float> src = { -1.0f, 0.5f, 0.0f, -0.25f };

    std::vector<uint8_t> pcm16(src.size() * 2);
    AudioConverter::ConvertFloatToPcm(src.data(), 2, 2, 16, false, pcm16.data());
    std::vector<float> round16(src.size());
    AudioConverter::ConvertPcmToFloat(pcm16.data(), 2, 2, 16, false, round16.data());
    for (std::size_t i = 0; i < src.size(); ++i) {
        assert(std::fabs(src[i] - round16[i]) < 0.001f);
    }

    std::vector<uint8_t> pcm24(src.size() * 3);
    AudioConverter::ConvertFloatToPcm(src.data(), 2, 2, 24, false, pcm24.data());
    std::vector<float> round24(src.size());
    AudioConverter::ConvertPcmToFloat(pcm24.data(), 2, 2, 24, false, round24.data());
    for (std::size_t i = 0; i < src.size(); ++i) {
        assert(std::fabs(src[i] - round24[i]) < 0.0001f);
    }

    const PeakLevels peaks = AudioConverter::MeasurePeaks(src.data(), 2, 2);
    assert(std::fabs(peaks.left - 1.0f) < 1e-5f);
    assert(std::fabs(peaks.right - 0.5f) < 1e-5f);

    std::cout << "[PASS] TestPcmConversionsAndPeaks\n";
}

void TestLatencyTrackerSeparation() {
    const LatencyBreakdown btToPhys = LatencyTracker::Compute(
        10.0f, 5.0f, 480, 48000,
        SCAM_TRANSPORT_A2DP_SINK_LOOPBACK,
        SCAM_TRANSPORT_PHYSICAL);

    assert(std::fabs(btToPhys.measuredBufferLatencyMs - 10.0f) < 0.01f);
    assert(std::fabs(btToPhys.measuredEngineLatencyMs - 25.0f) < 0.01f);
    assert(btToPhys.estimatedBluetoothLatencyMs > 50.0f);

    const LatencyBreakdown physOnly = LatencyTracker::Compute(
        4.0f, 4.0f, 240, 48000,
        SCAM_TRANSPORT_VIRTUAL_SCAM_INPUT,
        SCAM_TRANSPORT_PHYSICAL);
    assert(physOnly.estimatedBluetoothLatencyMs == 0.0f);

    std::cout << "[PASS] TestLatencyTrackerSeparation\n";
}

void TestDownmixOverrunAndAbiContracts() {
    // 1. Stereo 48kHz -> Mono 16kHz (e.g. Mode 3 Physical->Bluetooth HFP)
    AudioConverter hfpConv;
    hfpConv.Configure(48000, 2, 16000, 1, 1024);
    assert(hfpConv.IsResamplingActive());

    std::vector<float> stereoIn(480 * 2);
    for (std::size_t f = 0; f < 480; ++f) {
        stereoIn[f * 2] = 0.8f;
        stereoIn[f * 2 + 1] = 0.2f;
    }
    std::size_t outFrames = 0;
    const float* monoOut1 = hfpConv.Process(stereoIn.data(), 480, outFrames);
    assert(outFrames >= 158 && outFrames <= 162);
    assert(monoOut1[0] == 0.0f); // anti-click fade-in starts at 0

    const float* monoOut2 = hfpConv.Process(stereoIn.data(), 480, outFrames);
    assert(outFrames >= 158 && outFrames <= 162);
    assert(std::fabs(monoOut2[10] - 0.5f) < 0.02f);

    // 2. RingBuffer Overrun tracking (minimum capacity is 256)
    LockFreeRingBuffer smallRb;
    smallRb.Resize(64);
    std::vector<float> flood(512, 1.0f);
    const std::size_t pushed = smallRb.Push(flood.data(), flood.size());
    assert(pushed < flood.size());
    assert(smallRb.Overruns() >= 1);

    // 3. C ABI struct & enum checks matching AudioEngineInterop.cs
    assert(SCAM_CAPTURE_PASSTHROUGH_MON == 3);
    ScamEngineConfig cfg{};
    cfg.passthroughMonitorOnly = 1;
    assert(sizeof(cfg.inputDeviceId) == 256 * sizeof(wchar_t));
    assert(sizeof(cfg.outputDeviceId) == 256 * sizeof(wchar_t));
    assert(sizeof(cfg.a2dpSourceHint) == 128 * sizeof(wchar_t));
    assert(sizeof(cfg.loopbackFallbackEndpointId) == 256 * sizeof(wchar_t));

    ScamA2dpSessionProbe probe{};
    assert(sizeof(probe.hostRenderEndpointId) == 256 * sizeof(wchar_t));

    std::cout << "[PASS] TestDownmixOverrunAndAbiContracts\n";
}

} // namespace

int main() {
    TestLockFreeRingBufferSingleThread();
    TestLockFreeRingBufferConcurrentStress();
    TestAudioConverterNativeBypass();
    TestAudioConverterResampling();
    TestPcmConversionsAndPeaks();
    TestLatencyTrackerSeparation();
    TestDownmixOverrunAndAbiContracts();
    std::cout << "All ScamBluetooth C++20 AudioEngine tests PASSED.\n";
    return 0;
}
