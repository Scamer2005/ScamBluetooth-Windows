#pragma once

#include "scam_audio_types.h"
#include <mmdeviceapi.h>

namespace scam::audio {

class A2dpSessionResolver {
public:
    static bool IsProcessLoopbackSupported();

    static HRESULT ProbeActiveA2dpSession(
        IMMDeviceEnumerator* enumerator,
        const wchar_t* sourceNameHint,
        ScamA2dpSessionProbe& outProbe);
};

} // namespace scam::audio
