#pragma once

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <algorithm>
#include <vector>

namespace scam::audio {

/// Wait-free Single-Producer Single-Consumer (SPSC) ring buffer for interleaved float PCM samples.
/// Designed for real-time audio callbacks: zero heap allocations and zero mutex locks in push/pop.
class LockFreeRingBuffer {
public:
    explicit LockFreeRingBuffer(std::size_t capacitySamples = 0) {
        if (capacitySamples > 0) {
            Resize(capacitySamples);
        }
    }

    void Resize(std::size_t requestedCapacitySamples) {
        std::size_t cap = 256;
        while (cap < requestedCapacitySamples) {
            cap <<= 1;
        }
        buffer_.assign(cap, 0.0f);
        mask_ = cap - 1;
        capacity_ = cap;
        Reset();
    }

    void Reset() noexcept {
        writeIndex_.store(0, std::memory_order_relaxed);
        readIndex_.store(0, std::memory_order_relaxed);
        underruns_.store(0, std::memory_order_relaxed);
        overruns_.store(0, std::memory_order_relaxed);
    }

    std::size_t Capacity() const noexcept { return capacity_; }

    std::size_t AvailableRead() const noexcept {
        const std::size_t w = writeIndex_.load(std::memory_order_acquire);
        const std::size_t r = readIndex_.load(std::memory_order_relaxed);
        return w - r;
    }

    std::size_t AvailableWrite() const noexcept {
        const std::size_t r = readIndex_.load(std::memory_order_acquire);
        const std::size_t w = writeIndex_.load(std::memory_order_relaxed);
        return capacity_ - (w - r);
    }

    std::size_t Push(const float* data, std::size_t sampleCount) noexcept {
        if (sampleCount == 0 || capacity_ == 0 || data == nullptr) {
            return 0;
        }

        const std::size_t w = writeIndex_.load(std::memory_order_relaxed);
        const std::size_t r = readIndex_.load(std::memory_order_acquire);
        const std::size_t freeSpace = capacity_ - (w - r);

        std::size_t toWrite = sampleCount;
        if (toWrite > freeSpace) {
            overruns_.fetch_add(1, std::memory_order_relaxed);
            toWrite = freeSpace;
        }
        if (toWrite == 0) {
            return 0;
        }

        const std::size_t writePos = w & mask_;
        const std::size_t firstChunk = std::min(toWrite, capacity_ - writePos);
        std::memcpy(&buffer_[writePos], data, firstChunk * sizeof(float));

        const std::size_t secondChunk = toWrite - firstChunk;
        if (secondChunk > 0) {
            std::memcpy(&buffer_[0], data + firstChunk, secondChunk * sizeof(float));
        }

        writeIndex_.store(w + toWrite, std::memory_order_release);
        return toWrite;
    }

    std::size_t PopOrSilence(float* outData, std::size_t sampleCount) noexcept {
        if (sampleCount == 0 || outData == nullptr) {
            return 0;
        }
        if (capacity_ == 0) {
            std::memset(outData, 0, sampleCount * sizeof(float));
            return 0;
        }

        const std::size_t r = readIndex_.load(std::memory_order_relaxed);
        const std::size_t w = writeIndex_.load(std::memory_order_acquire);
        const std::size_t available = w - r;

        const std::size_t toRead = std::min(sampleCount, available);
        if (toRead > 0) {
            const std::size_t readPos = r & mask_;
            const std::size_t firstChunk = std::min(toRead, capacity_ - readPos);
            std::memcpy(outData, &buffer_[readPos], firstChunk * sizeof(float));

            const std::size_t secondChunk = toRead - firstChunk;
            if (secondChunk > 0) {
                std::memcpy(outData + firstChunk, &buffer_[0], secondChunk * sizeof(float));
            }

            readIndex_.store(r + toRead, std::memory_order_release);
        }

        if (toRead < sampleCount) {
            underruns_.fetch_add(1, std::memory_order_relaxed);
            std::memset(outData + toRead, 0, (sampleCount - toRead) * sizeof(float));
        }

        return toRead;
    }

    std::size_t TrimToMaxSamples(std::size_t maxLatencySamples) noexcept {
        const std::size_t r = readIndex_.load(std::memory_order_relaxed);
        const std::size_t w = writeIndex_.load(std::memory_order_acquire);
        const std::size_t available = w - r;
        if (available > maxLatencySamples) {
            const std::size_t drop = available - maxLatencySamples;
            readIndex_.store(r + drop, std::memory_order_release);
            return drop;
        }
        return 0;
    }

    uint64_t Underruns() const noexcept { return underruns_.load(std::memory_order_relaxed); }
    uint64_t Overruns() const noexcept { return overruns_.load(std::memory_order_relaxed); }

private:
    std::vector<float> buffer_;
    std::size_t capacity_{0};
    std::size_t mask_{0};

    alignas(64) std::atomic<std::size_t> writeIndex_{0};
    alignas(64) std::atomic<std::size_t> readIndex_{0};
    alignas(64) std::atomic<uint64_t> underruns_{0};
    alignas(64) std::atomic<uint64_t> overruns_{0};
};

} // namespace scam::audio
