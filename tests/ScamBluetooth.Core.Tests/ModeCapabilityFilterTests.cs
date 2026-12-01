using ScamBluetooth.Core.Models;
using Xunit;

namespace ScamBluetooth.Core.Tests;

public class ModeCapabilityFilterTests
{
    private static VirtualSpeakerStatus ActiveSpeaker() => new(
        IsEnabled: true,
        IsSupported: true,
        IsBluetoothRadioActive: true,
        IsReceivingAudio: true,
        ListeningSourceCount: 1,
        ConnectedSourceDeviceId: "bt-phone-1",
        ConnectedSourceDeviceName: "Pixel Phone",
        ConnectionStateLabel: "Aktiv",
        RequirementsSummary: "Win11",
        ErrorMessage: null);

    private static IReadOnlyList<AudioEndpointInfo> SampleEndpoints() => new[]
    {
        new AudioEndpointInfo("phys-spk", "Realtek Speakers", EndpointDirection.Render, TransportKind.Physical, 48000, 2, true, true),
        new AudioEndpointInfo("phys-dac", "USB DAC", EndpointDirection.Render, TransportKind.Physical, 48000, 2, true, false),
        new AudioEndpointInfo("phys-mic", "USB Microphone", EndpointDirection.Capture, TransportKind.Physical, 48000, 2, true, true),
        new AudioEndpointInfo("bt-hp-out", "Sony WH-1000XM5", EndpointDirection.Render, TransportKind.BluetoothA2dp, 48000, 2, true, false),
        new AudioEndpointInfo("bt-hp-in", "Sony Hands-Free Mic", EndpointDirection.Capture, TransportKind.BluetoothHfp, 16000, 1, true, false),
        new AudioEndpointInfo("scam-in", "ScamBluetooth Input", EndpointDirection.Capture, TransportKind.VirtualScamInput, 48000, 2, true, false),
        new AudioEndpointInfo("scam-out", "ScamBluetooth Output", EndpointDirection.Render, TransportKind.VirtualScamOutput, 48000, 2, true, false),
    };

    [Fact]
    public void ValidateRoute_EnablesPassthroughMonitor_WhenBtToPhysicalTargetsA2dpHostEndpoint()
    {
        var endpoints = SampleEndpoints();
        var speaker = ActiveSpeaker();
        var inputs = ModeCapabilityFilter.GetValidInputs(OperatingMode.BluetoothToPhysical, endpoints, speaker);
        var virtualSpk = inputs.Single(x => x.Id == ModeCapabilityFilter.VirtualSpeakerInputId);
        var hostDefaultSpk = endpoints.Single(x => x.Id == "phys-spk");

        var result = ModeCapabilityFilter.ValidateRoute(
            OperatingMode.BluetoothToPhysical,
            virtualSpk,
            hostDefaultSpk,
            a2dpSessionHostEndpointId: "phys-spk");

        Assert.True(result.IsAllowed);
        Assert.True(result.UsePassthroughMonitor);
    }

    [Fact]
    public void ValidateRoute_UsesNormalRouting_WhenBtToPhysicalTargetsDifferentSecondaryEndpoint()
    {
        var endpoints = SampleEndpoints();
        var speaker = ActiveSpeaker();
        var inputs = ModeCapabilityFilter.GetValidInputs(OperatingMode.BluetoothToPhysical, endpoints, speaker);
        var virtualSpk = inputs.Single(x => x.Id == ModeCapabilityFilter.VirtualSpeakerInputId);
        var secondaryDac = endpoints.Single(x => x.Id == "phys-dac");

        var result = ModeCapabilityFilter.ValidateRoute(
            OperatingMode.BluetoothToPhysical,
            virtualSpk,
            secondaryDac,
            a2dpSessionHostEndpointId: "phys-spk");

        Assert.True(result.IsAllowed);
        Assert.False(result.UsePassthroughMonitor);
    }

    [Fact]
    public void ValidateRoute_RejectsIdenticalInputAndOutputEndpoints()
    {
        var ep = new AudioEndpointInfo("same-ep", "Loop Endpoint", EndpointDirection.Render, TransportKind.BluetoothA2dp, 48000, 2, true, false);
        var result = ModeCapabilityFilter.ValidateRoute(OperatingMode.BluetoothToBluetooth, ep, ep, null);

        Assert.False(result.IsAllowed);
        Assert.Contains("Rückkopplungsschutz", result.RejectionReason);
    }

    [Fact]
    public void ValidateRoute_RejectsBtToBtSelfLoopWhenTargetHostsA2dpSink()
    {
        var endpoints = SampleEndpoints();
        var speaker = ActiveSpeaker();
        var inputs = ModeCapabilityFilter.GetValidInputs(OperatingMode.BluetoothToBluetooth, endpoints, speaker);
        var virtualSpk = inputs.Single(x => x.Id == ModeCapabilityFilter.VirtualSpeakerInputId);
        var btOut = endpoints.Single(x => x.Id == "bt-hp-out");

        var result = ModeCapabilityFilter.ValidateRoute(
            OperatingMode.BluetoothToBluetooth,
            virtualSpk,
            btOut,
            a2dpSessionHostEndpointId: "bt-hp-out");

        Assert.False(result.IsAllowed);
        Assert.Contains("Rückkopplungsschutz", result.RejectionReason);
    }

    [Fact]
    public void ModeFilters_StrictlySeparateAllowedInputsAndOutputsPerMode()
    {
        var endpoints = SampleEndpoints();
        var speaker = ActiveSpeaker();

        var m1Out = ModeCapabilityFilter.GetValidOutputs(OperatingMode.BluetoothToPhysical, endpoints, ModeCapabilityFilter.VirtualSpeakerInputId);
        Assert.DoesNotContain(m1Out, e => e.IsBluetooth);
        Assert.Contains(m1Out, e => e.Id == "scam-out");

        var m3In = ModeCapabilityFilter.GetValidInputs(OperatingMode.PhysicalToBluetooth, endpoints, speaker);
        Assert.DoesNotContain(m3In, e => e.IsBluetooth);
        Assert.Contains(m3In, e => e.Id == "scam-in");
        Assert.Contains(m3In, e => e.Id == "phys-mic");

        var m3Out = ModeCapabilityFilter.GetValidOutputs(OperatingMode.PhysicalToBluetooth, endpoints, "phys-mic");
        Assert.All(m3Out, e => Assert.True(e.IsBluetooth));
    }

    [Fact]
    public void BluetoothDeviceInfo_ReflectsA2dpActionLabelsAndBadges()
    {
        var listening = new BluetoothDeviceInfo(
            "id1", "Galaxy S24", "AA:BB:CC:11:22:33", true, true,
            BluetoothProfileCapabilities.A2dpSource,
            BluetoothDeviceClassification.ExternalAudioSource,
            null,
            IsA2dpSinkAvailable: true,
            IsA2dpSinkOpened: false);

        Assert.Equal("Audio empfangen (Öffnen)", listening.A2dpActionLabel);
        Assert.Equal("A2DP Sink bereit (lauscht)", listening.A2dpStatusBadge);

        var opened = listening with { IsA2dpSinkOpened = true };
        Assert.Equal("Verbindung trennen", opened.A2dpActionLabel);
        Assert.Equal("A2DP Sink aktiv", opened.A2dpStatusBadge);
    }
}
