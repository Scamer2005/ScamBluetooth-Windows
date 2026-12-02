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

public enum CaptureModeKind
{
    DirectEndpoint = 0,
    ProcessLoopback = 1,
    EndpointLoopback = 2,
    PassthroughMonitor = 3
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
    string? ConnectedA2dpSourceState,
    bool IsA2dpSinkAvailable = false,
    bool IsA2dpSinkOpened = false,
    string? A2dpSinkConnectionId = null)
{
    public bool IsExternalDevice =>
        Classification is BluetoothDeviceClassification.ExternalAudioSource
            or BluetoothDeviceClassification.ExternalAudioOutput
            or BluetoothDeviceClassification.ExternalDualRole;

    public string A2dpActionLabel => IsA2dpSinkOpened ? "Verbindung trennen" : "Audio empfangen (Öffnen)";

    public string A2dpStatusBadge => IsA2dpSinkOpened
        ? "A2DP Sink aktiv"
        : IsA2dpSinkAvailable
            ? "A2DP Sink bereit (lauscht)"
            : (IsConnected ? "Verbunden" : (IsPaired ? "Gekoppelt" : "Verfügbar"));

    public string AddressAndProfileSummary => $"{BluetoothAddress}  ·  {ProfileSummary}";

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
    bool IsBluetoothRadioActive,
    bool IsReceivingAudio,
    int ListeningSourceCount,
    string? ConnectedSourceDeviceId,
    string? ConnectedSourceDeviceName,
    string ConnectionStateLabel,
    string RequirementsSummary,
    string? ErrorMessage);

public sealed record VirtualMicrophoneStatus(
    bool IsEnabledRequested,
    bool IsPlatformSupported,
    string StatusLabel,
    string TechnicalLimitationReason);

public sealed record VirtualDriverStatus(
    bool IsRootDeviceCreated,
    bool IsDriverInstalled,
    bool IsScamInputPresent,
    bool IsScamOutputPresent,
    uint PnpProblemCode,
    bool IsTestSigningEnabled,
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
    string StatusMessage,
    CaptureModeKind CaptureMode = CaptureModeKind.DirectEndpoint,
    string ActiveSessionInfo = "")
{
    public string CaptureModeLabel => CaptureMode switch
    {
        CaptureModeKind.ProcessLoopback => "Isoliertes Process-Loopback",
        CaptureModeKind.EndpointLoopback => "A2DP-Host-Endpoint-Loopback",
        CaptureModeKind.PassthroughMonitor => "Natives Passthrough-Monitoring",
        _ => "Direkter WASAPI-Endpunkt"
    };
}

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

public sealed record RouteValidationResult(
    bool IsAllowed,
    bool UsePassthroughMonitor,
    string? RejectionReason);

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
                list.Add(new AudioEndpointInfo(
                    VirtualSpeakerInputId,
                    speakerStatus.ConnectedSourceDeviceName is { Length: > 0 } src
                        ? $"ScamBluetooth Speaker (A2DP Sink ← {src})"
                        : "ScamBluetooth Speaker (A2DP Sink Empfänger)",
                    EndpointDirection.Capture,
                    TransportKind.A2dpSinkLoopback,
                    48000,
                    2,
                    speakerStatus.IsEnabled && speakerStatus.IsSupported,
                    false));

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
                    if (!ep.IsActive || string.Equals(ep.Id, excludedInputId, StringComparison.OrdinalIgnoreCase)) continue;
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
                    if (!ep.IsActive || string.Equals(ep.Id, excludedInputId, StringComparison.OrdinalIgnoreCase)) continue;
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

    public static RouteValidationResult ValidateRoute(
        OperatingMode mode,
        AudioEndpointInfo? input,
        AudioEndpointInfo? output,
        string? a2dpSessionHostEndpointId)
    {
        if (input is null)
        {
            return new RouteValidationResult(false, false, "Kein kompatibles Input-Gerät ausgewählt.");
        }
        if (output is null)
        {
            return new RouteValidationResult(false, false, "Kein kompatibles Output-Gerät ausgewählt.");
        }

        if (string.Equals(input.Id, output.Id, StringComparison.OrdinalIgnoreCase))
        {
            return new RouteValidationResult(false, false, "Rückkopplungsschutz: Eingang und Ausgang dürfen nicht identisch sein.");
        }

        if (input.IsVirtualScam && output.IsVirtualScam && input.TransportKind == output.TransportKind)
        {
            return new RouteValidationResult(false, false, "Rückkopplungsschutz: Virtuelle Schnittstelle kann nicht auf sich selbst geroutet werden.");
        }

        if (input.Id == VirtualSpeakerInputId)
        {
            if (!input.IsActive)
            {
                return new RouteValidationResult(false, false, "ScamBluetooth Speaker (A2DP Sink) ist deaktiviert oder wird vom System nicht unterstützt.");
            }

            if (!string.IsNullOrWhiteSpace(a2dpSessionHostEndpointId) &&
                string.Equals(output.Id, a2dpSessionHostEndpointId, StringComparison.OrdinalIgnoreCase))
            {
                if (mode == OperatingMode.BluetoothToPhysical)
                {
                    // Prevent double-audio/echo: monitor natively without duplicate render
                    return new RouteValidationResult(true, UsePassthroughMonitor: true, null);
                }

                return new RouteValidationResult(
                    false,
                    false,
                    "Rückkopplungsschutz: Das gewählte Bluetooth-Zielgerät dient bereits als Windows-A2DP-Host-Ausgang.");
            }
        }

        return new RouteValidationResult(true, false, null);
    }
}
