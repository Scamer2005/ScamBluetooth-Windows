using System.Runtime.InteropServices;
using Microsoft.Win32;
using ScamBluetooth.AudioHost.Bluetooth;
using ScamBluetooth.Core.Ipc;
using ScamBluetooth.Core.Models;
using ScamBluetooth.Core.Native;
using ScamBluetooth.Core.Settings;

namespace ScamBluetooth.AudioHost.Routing;

public sealed class AudioRoutingCoordinator : IDisposable
{
    private readonly SettingsStore _settingsStore;
    private readonly BluetoothDeviceManager _btManager;
    private readonly A2dpSinkHost _a2dpSinkHost;
    private readonly object _engineLock = new();

    private IntPtr _engineHandle = IntPtr.Zero;
    private ScamDeviceChangedCallbackNative? _deviceChangedCallback;
    private AppSettings _settings;
    private IReadOnlyList<AudioEndpointInfo> _cachedEndpoints = Array.Empty<AudioEndpointInfo>();

    private bool _userWantsStreaming;
    private string? _activeAlertMessage;
    private bool _activeAlertIsError;
    private CancellationTokenSource? _recoveryCts;
    private bool _serviceRunning;
    private bool _disposed;

    public event Action? StateUpdated;

    public AudioRoutingCoordinator(SettingsStore settingsStore)
    {
        _settingsStore = settingsStore;
        _settings = _settingsStore.Load();
        _btManager = new BluetoothDeviceManager();
        _a2dpSinkHost = new A2dpSinkHost();

        _btManager.DevicesChanged += OnDevicesOrBluetoothChanged;
        _a2dpSinkHost.StateChanged += OnDevicesOrBluetoothChanged;
    }

    public async Task InitializeAsync()
    {
        int hr = AudioEngineInterop.scam_engine_create(out _engineHandle);
        if (hr < 0 || _engineHandle == IntPtr.Zero)
        {
            _activeAlertMessage = $"Native Audio-Engine konnte nicht geladen werden (HRESULT 0x{hr:X8}).";
            _activeAlertIsError = true;
            return;
        }

        _deviceChangedCallback = _ => OnDevicesOrBluetoothChanged();
        AudioEngineInterop.scam_engine_register_device_callback(_engineHandle, _deviceChangedCallback, IntPtr.Zero);

        RefreshEndpoints();
        _btManager.Start();
        await _a2dpSinkHost.SetEnabledAsync(_settings.EnableScamBluetoothSpeaker);
        ApplyAutoStartRegistry(_settings.AutoStartWithWindows);

        var svcHealth = await NamedPipeClientHelper.QueryServiceHealthAsync();
        _serviceRunning = svcHealth?.ServiceActive ?? false;
    }

    public async Task<IpcResponse> HandleCommandAsync(IpcRequest req)
    {
        switch (req.Command)
        {
            case IpcCommandType.GetStatusSnapshot:
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            case IpcCommandType.SetMode when req.Mode.HasValue:
                SetOperatingMode(req.Mode.Value);
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            case IpcCommandType.SelectEndpoints:
                SelectEndpoints(req.InputDeviceId, req.OutputDeviceId);
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            case IpcCommandType.StartStream:
                var startResult = StartRouting();
                return new IpcResponse
                {
                    Success = startResult.ok,
                    ErrorMessage = startResult.error,
                    Snapshot = BuildSnapshot()
                };

            case IpcCommandType.StopStream:
                StopRouting(userInitiated: true);
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            case IpcCommandType.ToggleVirtualSpeaker when req.EnableVirtualSpeaker.HasValue:
                _settings.EnableScamBluetoothSpeaker = req.EnableVirtualSpeaker.Value;
                _settingsStore.Save(_settings);
                await _a2dpSinkHost.SetEnabledAsync(_settings.EnableScamBluetoothSpeaker);
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            case IpcCommandType.ConnectA2dpSource when !string.IsNullOrWhiteSpace(req.TargetBluetoothDeviceId):
                await _a2dpSinkHost.ConnectSourceAsync(req.TargetBluetoothDeviceId);
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            case IpcCommandType.DisconnectA2dpSource:
                _a2dpSinkHost.DisconnectActiveSource();
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            case IpcCommandType.UpdateAudioSettings when req.UpdatedSettings is not null:
                ApplyUpdatedSettings(req.UpdatedSettings);
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            case IpcCommandType.RefreshDevices:
                RefreshEndpoints();
                await _btManager.RefreshAllAsync();
                var svc = await NamedPipeClientHelper.QueryServiceHealthAsync();
                _serviceRunning = svc?.ServiceActive ?? false;
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            default:
                return new IpcResponse { Success = false, ErrorMessage = "Unbekannter IPC-Befehl.", Snapshot = BuildSnapshot() };
        }
    }

    public void SetOperatingMode(OperatingMode mode)
    {
        if (_settings.LastMode == mode) return;
        bool wasRunning = _userWantsStreaming;
        StopRouting(userInitiated: false);

        _settings.LastMode = mode;
        _settingsStore.Save(_settings);
        _activeAlertMessage = null;
        _activeAlertIsError = false;

        if (wasRunning)
        {
            StartRouting();
        }
        StateUpdated?.Invoke();
    }

    public void SelectEndpoints(string? inputId, string? outputId)
    {
        var pref = _settings.ModePreferences[_settings.LastMode];
        if (inputId is not null) pref.PreferredInputId = inputId;
        if (outputId is not null) pref.PreferredOutputId = outputId;
        _settingsStore.Save(_settings);

        if (_userWantsStreaming)
        {
            StartRouting();
        }
        StateUpdated?.Invoke();
    }

    public (bool ok, string? error) StartRouting()
    {
        lock (_engineLock)
        {
            if (_engineHandle == IntPtr.Zero)
            {
                return (false, "Audio-Engine nicht initialisiert.");
            }

            RefreshEndpoints();
            var mode = _settings.LastMode;
            var pref = _settings.ModePreferences[mode];
            var speakerStatus = _a2dpSinkHost.GetSpeakerStatus();

            var validInputs = ModeCapabilityFilter.GetValidInputs(mode, _cachedEndpoints, speakerStatus);
            var selectedInput = validInputs.FirstOrDefault(e => e.Id == pref.PreferredInputId)
                             ?? validInputs.FirstOrDefault();

            var validOutputs = ModeCapabilityFilter.GetValidOutputs(mode, _cachedEndpoints, selectedInput?.Id);
            var selectedOutput = validOutputs.FirstOrDefault(e => e.Id == pref.PreferredOutputId)
                              ?? validOutputs.FirstOrDefault();

            if (selectedInput is null || selectedOutput is null)
            {
                _userWantsStreaming = false;
                var msg = selectedInput is null
                    ? "Kein kompatibles Input-Gerät für den gewählten Modus verfügbar."
                    : "Kein kompatibles Output-Gerät für den gewählten Modus verfügbar.";
                _activeAlertMessage = msg;
                _activeAlertIsError = true;
                return (false, msg);
            }

            pref.PreferredInputId = selectedInput.Id;
            pref.PreferredOutputId = selectedOutput.Id;
            _settingsStore.Save(_settings);

            bool useProcessLoopback = selectedInput.Id == ModeCapabilityFilter.VirtualSpeakerInputId;

            var cfg = new ScamEngineConfigNative
            {
                Mode = (int)mode,
                InputDeviceId = useProcessLoopback ? string.Empty : selectedInput.Id,
                OutputDeviceId = selectedOutput.Id,
                UseProcessLoopback = useProcessLoopback ? 1u : 0u,
                TargetLoopbackPid = useProcessLoopback ? _a2dpSinkHost.CurrentHostProcessId : 0u,
                PreferredSampleRate = _settings.PreferredSampleRate,
                BufferFrames = Math.Clamp(_settings.BufferFrames, 64u, 2048u),
                PreferExclusiveMode = _settings.PreferExclusiveMode ? 1u : 0u,
                InputTransportKind = (int)selectedInput.TransportKind,
                OutputTransportKind = (int)selectedOutput.TransportKind
            };

            int hr = AudioEngineInterop.scam_engine_start(_engineHandle, ref cfg);
            if (hr < 0)
            {
                _userWantsStreaming = false;
                var errMsg = $"Stream-Start fehlgeschlagen (HRESULT 0x{hr:X8}).";
                _activeAlertMessage = errMsg;
                _activeAlertIsError = true;
                return (false, errMsg);
            }

            _userWantsStreaming = true;
            _activeAlertMessage = null;
            _activeAlertIsError = false;
            return (true, null);
        }
    }

    public void StopRouting(bool userInitiated)
    {
        lock (_engineLock)
        {
            if (userInitiated)
            {
                _userWantsStreaming = false;
                _recoveryCts?.Cancel();
            }

            if (_engineHandle != IntPtr.Zero)
            {
                AudioEngineInterop.scam_engine_stop(_engineHandle);
            }
        }
    }

    public HostStatusSnapshot BuildSnapshot()
    {
        RefreshEndpoints();
        var telemetry = ReadTelemetry();
        var speaker = _a2dpSinkHost.GetSpeakerStatus();
        var mic = A2dpSinkHost.GetMicrophoneStatus();

        var mode = _settings.LastMode;
        var pref = _settings.ModePreferences[mode];
        var scamIn = _cachedEndpoints.FirstOrDefault(e => e.TransportKind == TransportKind.VirtualScamInput);
        var scamOut = _cachedEndpoints.FirstOrDefault(e => e.TransportKind == TransportKind.VirtualScamOutput);

        var driverStatus = new VirtualDriverStatus(
            scamIn is not null || scamOut is not null,
            scamIn is not null,
            scamOut is not null,
            scamIn?.Id,
            scamOut?.Id,
            (scamIn is not null && scamOut is not null)
                ? "ScamBluetooth.SysVAD (WDM/KS) aktiv – beide virtuellen Schnittstellen betriebsbereit."
                : "Virtueller Treiber ScamBluetooth.SysVAD nicht aktiv oder Test-Signatur/Installation erforderlich.");

        // Check if engine transitioned into error state asynchronously due to device removal
        if (telemetry.State == StreamState.Error && _userWantsStreaming)
        {
            _activeAlertMessage = telemetry.StatusMessage;
            _activeAlertIsError = true;
            ScheduleAutoRecoveryIfConfigured();
        }

        return new HostStatusSnapshot(
            _serviceRunning,
            true,
            mode,
            pref.PreferredInputId,
            pref.PreferredOutputId,
            _cachedEndpoints,
            _btManager.GetExternalBluetoothAudioDevices(),
            speaker,
            mic,
            driverStatus,
            telemetry,
            _activeAlertMessage,
            _activeAlertIsError);
    }

    private void RefreshEndpoints()
    {
        if (_engineHandle == IntPtr.Zero) return;

        var buffer = new ScamEndpointInfoNative[64];
        int hr = AudioEngineInterop.scam_engine_enumerate_endpoints(_engineHandle, buffer, buffer.Length, out int count);
        if (hr < 0) return;

        int safeCount = Math.Min(count, buffer.Length);
        var list = new List<AudioEndpointInfo>(safeCount);
        for (int i = 0; i < safeCount; i++)
        {
            var raw = buffer[i];
            list.Add(new AudioEndpointInfo(
                raw.Id ?? string.Empty,
                raw.FriendlyName ?? "Unbekannt",
                (EndpointDirection)raw.Direction,
                (TransportKind)raw.TransportKind,
                raw.DefaultSampleRate,
                raw.Channels,
                raw.IsActive != 0,
                raw.IsDefault != 0));
        }

        _cachedEndpoints = list;
    }

    private EngineTelemetrySnapshot ReadTelemetry()
    {
        if (_engineHandle == IntPtr.Zero)
        {
            return new EngineTelemetrySnapshot(
                StreamState.Stopped, 0, 48000, 48000, 2, 2, _settings.BufferFrames,
                false, false, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "Engine nicht geladen");
        }

        AudioEngineInterop.scam_engine_get_telemetry(_engineHandle, out var t);
        return new EngineTelemetrySnapshot(
            (StreamState)t.State,
            t.LastErrorCode,
            t.InputSampleRate,
            t.OutputSampleRate,
            t.InputChannels,
            t.OutputChannels,
            t.EffectiveBufferFrames,
            t.ResamplingActive != 0,
            t.ExclusiveModeActive != 0,
            t.MeasuredEngineLatencyMs,
            t.MeasuredBufferLatencyMs,
            t.EstimatedBluetoothLatencyMs,
            t.InputPeakLeft,
            t.InputPeakRight,
            t.OutputPeakLeft,
            t.OutputPeakRight,
            t.FramesProcessed,
            t.UnderrunCount,
            t.OverrunCount,
            t.StatusMessage ?? string.Empty);
    }

    private void OnDevicesOrBluetoothChanged()
    {
        RefreshEndpoints();
        if (_userWantsStreaming && _settings.AutoResumeStreamOnReconnect)
        {
            var tel = ReadTelemetry();
            if (tel.State is StreamState.Error or StreamState.Stopped)
            {
                ScheduleAutoRecoveryIfConfigured();
            }
        }
        StateUpdated?.Invoke();
    }

    private void ScheduleAutoRecoveryIfConfigured()
    {
        if (_settings.RecoveryPolicy == DisconnectRecoveryPolicy.StopStream)
        {
            _userWantsStreaming = false;
            return;
        }

        if (_recoveryCts is not null && !_recoveryCts.IsCancellationRequested)
        {
            return;
        }

        _recoveryCts?.Dispose();
        _recoveryCts = new CancellationTokenSource();
        var token = _recoveryCts.Token;

        _ = Task.Run(async () =>
        {
            int[] delaysMs = { 750, 1500, 3000, 5000 };
            foreach (var delay in delaysMs)
            {
                if (token.IsCancellationRequested || !_userWantsStreaming) return;
                await Task.Delay(delay, token);

                var (ok, _) = StartRouting();
                if (ok)
                {
                    _activeAlertMessage = null;
                    _activeAlertIsError = false;
                    StateUpdated?.Invoke();
                    return;
                }
            }

            if (_settings.RecoveryPolicy == DisconnectRecoveryPolicy.FallbackToVirtual)
            {
                var scamOut = _cachedEndpoints.FirstOrDefault(e => e.TransportKind == TransportKind.VirtualScamOutput);
                if (scamOut is not null)
                {
                    _settings.ModePreferences[_settings.LastMode].PreferredOutputId = scamOut.Id;
                    StartRouting();
                }
            }
        }, token);
    }

    private void ApplyUpdatedSettings(AppSettings updated)
    {
        bool restartNeeded =
            _settings.BufferFrames != updated.BufferFrames ||
            _settings.PreferredSampleRate != updated.PreferredSampleRate ||
            _settings.PreferExclusiveMode != updated.PreferExclusiveMode;

        _settings.BufferFrames = Math.Clamp(updated.BufferFrames, 64u, 2048u);
        _settings.PreferredSampleRate = updated.PreferredSampleRate;
        _settings.PreferExclusiveMode = updated.PreferExclusiveMode;
        _settings.AutoStartWithWindows = updated.AutoStartWithWindows;
        _settings.CloseToBackground = updated.CloseToBackground;
        _settings.AutoResumeStreamOnReconnect = updated.AutoResumeStreamOnReconnect;
        _settings.RecoveryPolicy = updated.RecoveryPolicy;

        _settingsStore.Save(_settings);
        ApplyAutoStartRegistry(_settings.AutoStartWithWindows);

        if (restartNeeded && _userWantsStreaming)
        {
            StartRouting();
        }
    }

    private static void ApplyAutoStartRegistry(bool enabled)
    {
        try
        {
            const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
            using var key = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
            if (key is null) return;

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue("ScamBluetooth.AudioHost", $"\"{exePath}\" --background");
                }
            }
            else
            {
                key.DeleteValue("ScamBluetooth.AudioHost", throwOnMissingValue: false);
            }
        }
        catch
        {
            // Registry access may be restricted by group policy
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _recoveryCts?.Cancel();
        StopRouting(userInitiated: true);
        _btManager.Dispose();
        _a2dpSinkHost.Dispose();
        if (_engineHandle != IntPtr.Zero)
        {
            AudioEngineInterop.scam_engine_destroy(_engineHandle);
            _engineHandle = IntPtr.Zero;
        }
    }
}
