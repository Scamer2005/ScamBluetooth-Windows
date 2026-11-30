#pragma once

#include <ntddk.h>

// Non-paged kernel cyclic buffer bridging Render Pin DMA memory -> Capture Pin DMA memory
// within each virtual device pair (ScamBluetooth Input and ScamBluetooth Output).
class KernelLoopbackPipe {
public:
    static constexpr ULONG kPipeBytes = 192000 * 4 * 2; // ~1 second at 192kHz stereo 32-bit float

    NTSTATUS Initialize() {
        KeInitializeSpinLock(&lock_);
        buffer_ = static_cast<PUCHAR>(ExAllocatePool2(POOL_FLAG_NON_PAGED, kPipeBytes, 'maCS'));
        if (!buffer_) {
            return STATUS_INSUFFICIENT_RESOURCES;
        }
        RtlZeroMemory(buffer_, kPipeBytes);
        writePos_ = 0;
        readPos_ = 0;
        activeProducers_ = 0;
        return STATUS_SUCCESS;
    }

    VOID Cleanup() {
        if (buffer_) {
            ExFreePoolWithTag(buffer_, 'maCS');
            buffer_ = nullptr;
        }
    }

    VOID RegisterProducer() {
        InterlockedIncrement(&activeProducers_);
    }

    VOID UnregisterProducer() {
        if (InterlockedDecrement(&activeProducers_) <= 0) {
            KIRQL oldIrql;
            KeAcquireSpinLock(&lock_, &oldIrql);
            readPos_ = writePos_;
            KeReleaseSpinLock(&lock_, oldIrql);
        }
    }

    VOID Write(_In_reads_bytes_(byteCount) const UCHAR* src, _In_ ULONG byteCount) {
        if (!buffer_ || !src || byteCount == 0) return;

        KIRQL oldIrql;
        KeAcquireSpinLock(&lock_, &oldIrql);

        const ULONG toCopy = (byteCount > kPipeBytes) ? kPipeBytes : byteCount;
        const UCHAR* ptr = src + (byteCount - toCopy);

        ULONG first = min(toCopy, kPipeBytes - writePos_);
        RtlCopyMemory(buffer_ + writePos_, ptr, first);
        if (toCopy > first) {
            RtlCopyMemory(buffer_, ptr + first, toCopy - first);
        }

        writePos_ = (writePos_ + toCopy) % kPipeBytes;
        KeReleaseSpinLock(&lock_, oldIrql);
    }

    VOID ReadOrSilence(_Out_writes_bytes_(byteCount) UCHAR* dst, _In_ ULONG byteCount) {
        if (!dst || byteCount == 0) return;

        if (!buffer_ || InterlockedCompareExchange(&activeProducers_, 0, 0) <= 0) {
            RtlZeroMemory(dst, byteCount);
            return;
        }

        KIRQL oldIrql;
        KeAcquireSpinLock(&lock_, &oldIrql);

        ULONG available = (writePos_ >= readPos_)
            ? (writePos_ - readPos_)
            : (kPipeBytes - readPos_ + writePos_);

        ULONG toRead = min(byteCount, available);
        if (toRead > 0) {
            ULONG first = min(toRead, kPipeBytes - readPos_);
            RtlCopyMemory(dst, buffer_ + readPos_, first);
            if (toRead > first) {
                RtlCopyMemory(dst + first, buffer_, toRead - first);
            }
            readPos_ = (readPos_ + toRead) % kPipeBytes;
        }

        KeReleaseSpinLock(&lock_, oldIrql);

        if (toRead < byteCount) {
            RtlZeroMemory(dst + toRead, byteCount - toRead);
        }
    }

private:
    KSPIN_LOCK lock_{};
    PUCHAR buffer_{nullptr};
    ULONG writePos_{0};
    ULONG readPos_{0};
    volatile LONG activeProducers_{0};
};
