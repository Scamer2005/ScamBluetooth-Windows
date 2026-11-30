namespace ScamBluetooth.Core.Models;

public enum OperatingMode
{
    BluetoothToPhysical = 0,
    BluetoothToBluetooth = 1,
    PhysicalToBluetooth = 2
}

public enum StreamState
{
    Stopped = 0,
    Starting = 1,
    Running = 2,
    Recovering = 3,
    Error = 4
}

public enum EndpointDirection
{
    Capture = 0,
    Render = 1
}

public enum TransportKind
{
    Physical = 0,
    BluetoothA2dp = 1,
    BluetoothHfp = 2,
    VirtualScamInput = 3,
    VirtualScamOutput = 4,
    A2dpSinkLoopback = 5
}

public enum DisconnectRecoveryPolicy
{
    AutoReconnect = 0,
    FallbackToVirtual = 1,
    StopStream = 2
}

public enum BluetoothDeviceClassification
{
    ExternalAudioSource = 0,
    ExternalAudioOutput = 1,
    ExternalDualRole = 2,
    OwnVirtualSpeakerIdentity = 3,
    OwnVirtualMicrophoneIdentity = 4
}

[Flags]
public enum BluetoothProfileCapabilities
{
    None = 0,
    A2dpSource = 1 << 0,
    A2dpSink = 1 << 1,
    HfpAudioGateway = 1 << 2,
    HfpHandsFree = 1 << 3,
    Headset = 1 << 4
}

public sealed record AudioEndpointInfo(
    string Id,
    string FriendlyName,
    EndpointDirection Direction,
    TransportKind TransportKind,
    uint DefaultSampleRate,
    ushort Channels,
    bool IsActive,
    bool IsDefault)
{
    public bool IsBluetooth =>
        TransportKind is TransportKind.BluetoothA2dp or TransportKind.BluetoothHfp or TransportKind.A2dpSinkLoopback;

    public bool IsVirtualScam =>
        TransportKind is TransportKind.VirtualScamInput or TransportKind.VirtualScamOutput;
}

public sealed record BluetoothDeviceInfo(
    string DeviceId,
    string Name,
    string BluetoothAddress,
    bool IsPaired,
    bool IsConnected,
    BluetoothProfileCapabilities Profiles,
    BluetoothDeviceClassification Classification,
    string? ConnectedA2dpSourceState)
{
    public bool IsExternalDevice =>
        Classification is BluetoothDeviceClassification.ExternalAudioSource
            or BluetoothDeviceClassification.ExternalAudioOutput
            or BluetoothDeviceClassification.ExternalDualRole;

    public string ProfileSummary
    {
        get
        {
            var list = new List<string>();
            if (Profiles.HasFlag(BluetoothProfileCapabilities.A2dpSink)) list.Add("A2DP Sink");
            if (Profiles.HasFlag(BluetoothProfileCapabilities.A2dpSource)) list.Add("A2DP Source");
            if (Profiles.HasFlag(BluetoothProfileCapabilities.HfpHandsFree)) list.Add("HFP");
            if (Profiles.HasFlag(BluetoothProfileCapabilities.HfpAudioGateway)) list.Add("HFP AG");
            if (Profiles.HasFlag(BluetoothProfileCapabilities.Headset)) list.Add("HSP");
            return list.Count == 0 ? "Audio" : string.Join(" · ", list);
        }
    }
}

public sealed record VirtualSpeakerStatus(
    bool IsEnabled,
    bool IsSupported,
    bool IsReceivingAudio,
    string? ConnectedSourceDeviceId,
    string? ConnectedSourceDeviceName,
    string ConnectionStateLabel,
    string? ErrorMessage);

public sealed record VirtualMicrophoneStatus(
    bool IsEnabledRequested,
    bool IsPlatformSupported,
    string StatusLabel,
    string TechnicalLimitationReason);

public sealed record VirtualDriverStatus(
    bool IsDriverInstalled,
    bool IsScamInputPresent,
    bool IsScamOutputPresent,
    string? ScamInputEndpointId,
    string? ScamOutputEndpointId,
    string DiagnosticMessage);

public sealed record EngineTelemetrySnapshot(
    StreamState State,
    int LastErrorCode,
    uint InputSampleRate,
    uint OutputSampleRate,
    ushort InputChannels,
    ushort OutputChannels,
    uint EffectiveBufferFrames,
    bool ResamplingActive,
    bool ExclusiveModeActive,
    float MeasuredEngineLatencyMs,
    float MeasuredBufferLatencyMs,
    float EstimatedBluetoothLatencyMs,
    float InputPeakLeft,
    float InputPeakRight,
    float OutputPeakLeft,
    float OutputPeakRight,
    ulong FramesProcessed,
    ulong UnderrunCount,
    ulong OverrunCount,
    string StatusMessage);

public sealed record HostStatusSnapshot(
    bool ServiceRunning,
    bool AudioHostRunning,
    OperatingMode ActiveMode,
    string? SelectedInputId,
    string? SelectedOutputId,
    IReadOnlyList<AudioEndpointInfo> AllEndpoints,
    IReadOnlyList<BluetoothDeviceInfo> ExternalBluetoothDevices,
    VirtualSpeakerStatus VirtualSpeaker,
    VirtualMicrophoneStatus VirtualMicrophone,
    VirtualDriverStatus VirtualDriver,
    EngineTelemetrySnapshot Telemetry,
    string? ActiveAlertMessage,
    bool ActiveAlertIsError);

public static class ModeCapabilityFilter
{
    public const string VirtualSpeakerInputId = "scam://virtual-speaker-a2dp-sink";

    public static IReadOnlyList<AudioEndpointInfo> GetValidInputs(
        OperatingMode mode,
        IReadOnlyList<AudioEndpointInfo> endpoints,
        VirtualSpeakerStatus speakerStatus)
    {
        var list = new List<AudioEndpointInfo>();

        switch (mode)
        {
            case OperatingMode.BluetoothToPhysical:
            case OperatingMode.BluetoothToBluetooth:
                // Own virtual Bluetooth speaker (A2DP Sink via AudioPlaybackConnection)
                list.Add(new AudioEndpointInfo(
                    VirtualSpeakerInputId,
                    speakerStatus.ConnectedSourceDeviceName is { Length: > 0 } src
                        ? $"ScamBluetooth Speaker (A2DP Sink ← {src})"
                        : "ScamBluetooth Speaker (A2DP Sink Empfänger)",
                    EndpointDirection.Capture,
                    TransportKind.A2dpSinkLoopback,
                    48000,
                    2,
                    speakerStatus.IsEnabled,
                    false));

                // External Bluetooth Capture endpoints (e.g. Bluetooth Headset Mic / HFP)
                foreach (var ep in endpoints)
                {
                    if (ep.IsActive && ep.Direction == EndpointDirection.Capture &&
                        ep.TransportKind is TransportKind.BluetoothA2dp or TransportKind.BluetoothHfp)
                    {
                        list.Add(ep);
                    }
                }
                break;

            case OperatingMode.PhysicalToBluetooth:
                // Physical microphones/line-in AND virtual ScamBluetooth Input (loopback from apps)
                foreach (var ep in endpoints)
                {
                    if (!ep.IsActive) continue;
                    if (ep.Direction == EndpointDirection.Capture && ep.TransportKind == TransportKind.Physical)
                    {
                        list.Add(ep);
                    }
                    else if (ep.TransportKind == TransportKind.VirtualScamInput && ep.Direction == EndpointDirection.Capture)
                    {
                        list.Add(ep);
                    }
                }
                break;
        }

        return list;
    }

    public static IReadOnlyList<AudioEndpointInfo> GetValidOutputs(
        OperatingMode mode,
        IReadOnlyList<AudioEndpointInfo> endpoints,
        string? excludedInputId)
    {
        var list = new List<AudioEndpointInfo>();

        switch (mode)
        {
            case OperatingMode.BluetoothToPhysical:
                foreach (var ep in endpoints)
                {
                    if (!ep.IsActive || ep.Id == excludedInputId) continue;
                    if (ep.Direction == EndpointDirection.Render &&
                        ep.TransportKind is TransportKind.Physical or TransportKind.VirtualScamOutput)
                    {
                        list.Add(ep);
                    }
                }
                break;

            case OperatingMode.BluetoothToBluetooth:
            case OperatingMode.PhysicalToBluetooth:
                foreach (var ep in endpoints)
                {
                    if (!ep.IsActive || ep.Id == excludedInputId) continue;
                    if (ep.Direction == EndpointDirection.Render &&
                        ep.TransportKind is TransportKind.BluetoothA2dp or TransportKind.BluetoothHfp)
                    {
                        list.Add(ep);
                    }
                }
                break;
        }

        return list;
    }
}
