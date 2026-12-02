using Microsoft.Win32;
using ScamBluetooth.AudioHost.Bluetooth;
using ScamBluetooth.Core.Ipc;
using ScamBluetooth.Core.Models;
using ScamBluetooth.Core.Native;
using ScamBluetooth.Core.Settings;

namespace ScamBluetooth.AudioHost.Routing;

public sealed class AudioRoutingCoordinator : IDisposable
{
    private static readonly TimeSpan EndpointRefreshFallbackInterval = TimeSpan.FromSeconds(10);

    private readonly SettingsStore _settingsStore;
    private readonly BluetoothDeviceManager _btManager;
    private readonly A2dpSinkHost _a2dpSinkHost;
    private readonly object _engineLock = new();
    private readonly object _endpointRefreshLock = new();
    private readonly object _recoveryLock = new();
    private readonly SemaphoreSlim _healthRefreshGate = new(1, 1);

    private IntPtr _engineHandle = IntPtr.Zero;
    private ScamDeviceChangedCallbackNative? _deviceChangedCallback;
    private AppSettings _settings;
    private volatile IReadOnlyList<AudioEndpointInfo> _cachedEndpoints = Array.Empty<AudioEndpointInfo>();

    private volatile bool _endpointsDirty = true;
    private DateTimeOffset _lastEndpointRefresh = DateTimeOffset.MinValue;
    private int _deviceRefreshScheduled;

    private volatile bool _userWantsStreaming;
    private volatile string? _activeAlertMessage;
    private volatile bool _activeAlertIsError;
    private CancellationTokenSource? _recoveryCts;
    private ServiceHealthReport? _lastServiceHealth;
    private DateTimeOffset _lastServiceHealthQuery = DateTimeOffset.MinValue;
    private volatile bool _disposed;

    public event Action? StateUpdated;

    public AudioRoutingCoordinator(SettingsStore settingsStore)
    {
        _settingsStore = settingsStore;
        _settings = _settingsStore.Load();
        _btManager = new BluetoothDeviceManager();
        _a2dpSinkHost = new A2dpSinkHost();

        _btManager.DevicesChanged += ScheduleCoalescedDeviceRefresh;
        _a2dpSinkHost.StateChanged += ScheduleCoalescedDeviceRefresh;
        _a2dpSinkHost.UnexpectedSourceDisconnected += OnA2dpSourceDisconnected;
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

        // Never execute WASAPI calls synchronously inside MMDevAPI's notification callback thread
        _deviceChangedCallback = _ => ScheduleCoalescedDeviceRefresh();
        AudioEngineInterop.scam_engine_register_device_callback(_engineHandle, _deviceChangedCallback, IntPtr.Zero);

        RefreshEndpoints(force: true);
        _btManager.Start();
        await _a2dpSinkHost.SetEnabledAsync(_settings.EnableScamBluetoothSpeaker);
        ApplyAutoStartRegistry(_settings.AutoStartWithWindows);

        await RefreshServiceHealthAsync(force: true);
    }

    public async Task<IpcResponse> HandleCommandAsync(IpcRequest req)
    {
        if (_disposed)
        {
            return new IpcResponse { Success = false, ErrorMessage = "AudioHost wird beendet." };
        }

        switch (req.Command)
        {
            case IpcCommandType.GetStatusSnapshot:
                await RefreshServiceHealthAsync(force: false);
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
                if (!_settings.EnableScamBluetoothSpeaker &&
                    _settings.ModePreferences[_settings.LastMode].PreferredInputId == ModeCapabilityFilter.VirtualSpeakerInputId)
                {
                    StopRouting(userInitiated: false);
                }
                await _a2dpSinkHost.SetEnabledAsync(_settings.EnableScamBluetoothSpeaker);
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            case IpcCommandType.ConnectA2dpSource when !string.IsNullOrWhiteSpace(req.TargetBluetoothDeviceId):
                var (connOk, connErr) = await _a2dpSinkHost.ConnectSourceAsync(req.TargetBluetoothDeviceId);
                _endpointsDirty = true;
                return new IpcResponse
                {
                    Success = connOk,
                    ErrorMessage = connErr,
                    Snapshot = BuildSnapshot()
                };

            case IpcCommandType.DisconnectA2dpSource:
                await _a2dpSinkHost.DisconnectSourceAsync(req.TargetBluetoothDeviceId);
                _endpointsDirty = true;
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            case IpcCommandType.UpdateAudioSettings when req.UpdatedSettings is not null:
                ApplyUpdatedSettings(req.UpdatedSettings);
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            case IpcCommandType.RefreshDevices:
                RefreshEndpoints(force: true);
                await _btManager.RefreshAllAsync();
                await _a2dpSinkHost.RefreshAsync();
                await RefreshServiceHealthAsync(force: true);
                return new IpcResponse { Success = true, Snapshot = BuildSnapshot() };

            default:
                return new IpcResponse { Success = false, ErrorMessage = "Unbekannter IPC-Befehl.", Snapshot = BuildSnapshot() };
        }
    }

    public void SetOperatingMode(OperatingMode mode)
    {
        if (_disposed || _settings.LastMode == mode) return;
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
        RaiseStateUpdated();
    }

    public void SelectEndpoints(string? inputId, string? outputId)
    {
        if (_disposed) return;
        var pref = _settings.ModePreferences[_settings.LastMode];
        if (inputId is not null) pref.PreferredInputId = inputId;
        if (outputId is not null) pref.PreferredOutputId = outputId;
        _settingsStore.Save(_settings);

        if (_userWantsStreaming)
        {
            StartRouting();
        }
        RaiseStateUpdated();
    }

    public (bool ok, string? error) StartRouting()
    {
        if (_disposed)
        {
            return (false, "AudioHost wird beendet.");
        }

        lock (_engineLock)
        {
            if (_disposed || _engineHandle == IntPtr.Zero)
            {
                return (false, "Audio-Engine nicht initialisiert.");
            }

            RefreshEndpoints(force: true);
            var endpoints = _cachedEndpoints;
            var mode = _settings.LastMode;
            var pref = _settings.ModePreferences[mode];
            var speakerStatus = _a2dpSinkHost.GetSpeakerStatus();

            var validInputs = ModeCapabilityFilter.GetValidInputs(mode, endpoints, speakerStatus);
            var selectedInput = validInputs.FirstOrDefault(e => e.Id == pref.PreferredInputId)
                             ?? validInputs.FirstOrDefault();

            var validOutputs = ModeCapabilityFilter.GetValidOutputs(mode, endpoints, selectedInput?.Id);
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

            bool isVirtualSpeaker = selectedInput.Id == ModeCapabilityFilter.VirtualSpeakerInputId;
            ScamA2dpSessionProbeNative probe = default;
            if (isVirtualSpeaker)
            {
                AudioEngineInterop.scam_engine_probe_a2dp_session(
                    _engineHandle,
                    speakerStatus.ConnectedSourceDeviceName,
                    out probe);
            }

            var validation = ModeCapabilityFilter.ValidateRoute(
                mode,
                selectedInput,
                selectedOutput,
                isVirtualSpeaker ? probe.HostRenderEndpointId : null);

            if (!validation.IsAllowed)
            {
                _userWantsStreaming = false;
                _activeAlertMessage = validation.RejectionReason;
                _activeAlertIsError = true;
                return (false, validation.RejectionReason);
            }

            pref.PreferredInputId = selectedInput.Id;
            pref.PreferredOutputId = selectedOutput.Id;
            _settingsStore.Save(_settings);

            var cfg = new ScamEngineConfigNative
            {
                Mode = (int)mode,
                InputDeviceId = isVirtualSpeaker ? string.Empty : selectedInput.Id,
                OutputDeviceId = selectedOutput.Id,
                UseProcessLoopback = isVirtualSpeaker ? 1u : 0u,
                TargetLoopbackPid = (isVirtualSpeaker && probe.FoundSession != 0) ? probe.SessionProcessId : 0u,
                PreferredSampleRate = _settings.PreferredSampleRate,
                BufferFrames = Math.Clamp(_settings.BufferFrames, 64u, 2048u),
                PreferExclusiveMode = _settings.PreferExclusiveMode ? 1u : 0u,
                InputTransportKind = (int)selectedInput.TransportKind,
                OutputTransportKind = (int)selectedOutput.TransportKind,
                PassthroughMonitorOnly = validation.UsePassthroughMonitor ? 1u : 0u,
                A2dpSourceHint = speakerStatus.ConnectedSourceDeviceName ?? string.Empty,
                LoopbackFallbackEndpointId = isVirtualSpeaker ? (probe.HostRenderEndpointId ?? string.Empty) : string.Empty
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
        if (userInitiated)
        {
            _userWantsStreaming = false;
            CancelRecovery();
        }

        lock (_engineLock)
        {
            if (_engineHandle != IntPtr.Zero)
            {
                AudioEngineInterop.scam_engine_stop(_engineHandle);
            }
        }
    }

    public HostStatusSnapshot BuildSnapshot()
    {
        if (!_disposed)
        {
            RefreshEndpoints(force: false);
        }

        var endpoints = _cachedEndpoints;
        var telemetry = ReadTelemetry();
        var speaker = _a2dpSinkHost.GetSpeakerStatus();
        var mic = A2dpSinkHost.GetMicrophoneStatus();

        var mode = _settings.LastMode;
        var pref = _settings.ModePreferences[mode];
        var scamIn = endpoints.FirstOrDefault(e => e.TransportKind == TransportKind.VirtualScamInput);
        var scamOut = endpoints.FirstOrDefault(e => e.TransportKind == TransportKind.VirtualScamOutput);

        var serviceHealth = _lastServiceHealth;
        bool serviceActive = serviceHealth?.ServiceActive ?? false;
        bool rootCreated = serviceHealth?.RootDevicePresent ?? (scamIn is not null || scamOut is not null);
        uint pnpProblem = serviceHealth?.PnpProblemCode ?? 0;
        bool testSigning = serviceHealth?.TestSigningEnabled ?? false;

        string driverDiag;
        if (scamIn is not null && scamOut is not null)
        {
            driverDiag = "ScamBluetooth.SysVAD (WDM/KS) aktiv – beide virtuellen Schnittstellen betriebsbereit.";
        }
        else if (rootCreated && pnpProblem == 52)
        {
            driverDiag = testSigning
                ? "Root-Gerät vorhanden, Code 52 (Zertifikat nicht vertrauenswürdig oder Neustart ausstehend)."
                : "Root-Gerät vorhanden, aber Windows Test-Signatur-Modus ist aus (Code 52).";
        }
        else if (!string.IsNullOrWhiteSpace(serviceHealth?.Message) && serviceActive)
        {
            driverDiag = serviceHealth.Message;
        }
        else
        {
            driverDiag = "Virtueller Treiber ScamBluetooth.SysVAD nicht aktiv oder Setup erforderlich.";
        }

        var driverStatus = new VirtualDriverStatus(
            rootCreated,
            scamIn is not null || scamOut is not null,
            scamIn is not null,
            scamOut is not null,
            pnpProblem,
            testSigning,
            scamIn?.Id,
            scamOut?.Id,
            driverDiag);

        var enrichedDevices = _btManager.GetExternalBluetoothAudioDevices()
            .Select(d =>
            {
                var (isAvail, isOpened, connId) = _a2dpSinkHost.GetDeviceSinkState(d.BluetoothAddress, d.Name);
                return d with
                {
                    IsA2dpSinkAvailable = isAvail,
                    IsA2dpSinkOpened = isOpened,
                    A2dpSinkConnectionId = connId
                };
            })
            .ToList();

        if (telemetry.State == StreamState.Error && _userWantsStreaming)
        {
            _activeAlertMessage = telemetry.StatusMessage;
            _activeAlertIsError = true;
            ScheduleAutoRecoveryIfConfigured();
        }

        return new HostStatusSnapshot(
            serviceActive,
            !_disposed,
            mode,
            pref.PreferredInputId,
            pref.PreferredOutputId,
            endpoints,
            enrichedDevices,
            speaker,
            mic,
            driverStatus,
            telemetry,
            _activeAlertMessage ?? speaker.ErrorMessage,
            _activeAlertIsError || !string.IsNullOrWhiteSpace(speaker.ErrorMessage));
    }

    private async Task RefreshServiceHealthAsync(bool force)
    {
        if (_disposed) return;
        if (!force && (DateTimeOffset.UtcNow - _lastServiceHealthQuery) < TimeSpan.FromSeconds(3))
        {
            return;
        }

        if (!await _healthRefreshGate.WaitAsync(0))
        {
            return;
        }

        try
        {
            if (_disposed) return;
            if (!force && (DateTimeOffset.UtcNow - _lastServiceHealthQuery) < TimeSpan.FromSeconds(3))
            {
                return;
            }

            _lastServiceHealthQuery = DateTimeOffset.UtcNow;
            var health = await NamedPipeClientHelper.QueryServiceHealthAsync();
            if (health is not null)
            {
                _lastServiceHealth = health;
            }
        }
        catch
        {
            // Named-pipe query to Windows Service is best-effort
        }
        finally
        {
            try { _healthRefreshGate.Release(); } catch { }
        }
    }

    private void RefreshEndpoints(bool force)
    {
        if (_disposed || _engineHandle == IntPtr.Zero) return;

        if (!force && !_endpointsDirty &&
            (DateTimeOffset.UtcNow - _lastEndpointRefresh) < EndpointRefreshFallbackInterval)
        {
            return;
        }

        lock (_endpointRefreshLock)
        {
            if (_disposed || _engineHandle == IntPtr.Zero) return;
            if (!force && !_endpointsDirty &&
                (DateTimeOffset.UtcNow - _lastEndpointRefresh) < EndpointRefreshFallbackInterval)
            {
                return;
            }

            _endpointsDirty = false;
            _lastEndpointRefresh = DateTimeOffset.UtcNow;

            var buffer = new ScamEndpointInfoNative[64];
            int hr = AudioEngineInterop.scam_engine_enumerate_endpoints(_engineHandle, buffer, buffer.Length, out int count);
            if (hr < 0) return;

            int safeCount = Math.Clamp(count, 0, buffer.Length);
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
    }

    private EngineTelemetrySnapshot ReadTelemetry()
    {
        if (_disposed || _engineHandle == IntPtr.Zero)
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
            t.StatusMessage ?? string.Empty,
            (CaptureModeKind)t.CaptureModeKind,
            t.ActiveSessionInfo ?? string.Empty);
    }

    private void OnA2dpSourceDisconnected(string sourceName)
    {
        if (_disposed) return;
        _endpointsDirty = true;
        _activeAlertMessage = $"A2DP-Quelle '{sourceName}' getrennt. Verbindung über 'Bluetooth-Geräte' wiederherstellbar.";
        _activeAlertIsError = true;
        RaiseStateUpdated();
    }

    private void ScheduleCoalescedDeviceRefresh()
    {
        if (_disposed) return;
        _endpointsDirty = true;

        if (Interlocked.CompareExchange(ref _deviceRefreshScheduled, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(150);
            }
            catch
            {
                // ignore
            }
            finally
            {
                Interlocked.Exchange(ref _deviceRefreshScheduled, 0);
            }

            if (_disposed) return;

            try
            {
                RefreshEndpoints(force: true);
                if (_userWantsStreaming && _settings.AutoResumeStreamOnReconnect)
                {
                    var tel = ReadTelemetry();
                    if (tel.State is StreamState.Error or StreamState.Stopped)
                    {
                        ScheduleAutoRecoveryIfConfigured();
                    }
                }
                RaiseStateUpdated();
            }
            catch
            {
                // Keep coalesced background refresh resilient against transient device removal
            }
        });
    }

    private void CancelRecovery()
    {
        lock (_recoveryLock)
        {
            try { _recoveryCts?.Cancel(); } catch { }
            try { _recoveryCts?.Dispose(); } catch { }
            _recoveryCts = null;
        }
    }

    private void ScheduleAutoRecoveryIfConfigured()
    {
        if (_disposed) return;

        if (_settings.RecoveryPolicy == DisconnectRecoveryPolicy.StopStream)
        {
            _userWantsStreaming = false;
            return;
        }

        CancellationToken token;
        lock (_recoveryLock)
        {
            if (_disposed) return;
            if (_recoveryCts is not null && !_recoveryCts.IsCancellationRequested)
            {
                return;
            }

            try { _recoveryCts?.Dispose(); } catch { }
            _recoveryCts = new CancellationTokenSource();
            token = _recoveryCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                int[] delaysMs = { 750, 1500, 3000, 5000 };
                foreach (var delay in delaysMs)
                {
                    if (_disposed || token.IsCancellationRequested || !_userWantsStreaming) return;
                    await Task.Delay(delay, token);
                    if (_disposed || token.IsCancellationRequested || !_userWantsStreaming) return;

                    var (ok, _) = StartRouting();
                    if (ok)
                    {
                        _activeAlertMessage = null;
                        _activeAlertIsError = false;
                        RaiseStateUpdated();
                        return;
                    }
                }

                if (!_disposed && !token.IsCancellationRequested &&
                    _settings.RecoveryPolicy == DisconnectRecoveryPolicy.FallbackToVirtual)
                {
                    var scamOut = _cachedEndpoints.FirstOrDefault(e => e.TransportKind == TransportKind.VirtualScamOutput);
                    if (scamOut is not null)
                    {
                        _settings.ModePreferences[_settings.LastMode].PreferredOutputId = scamOut.Id;
                        StartRouting();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Expected when user stops stream or coordinator disposes
            }
            catch
            {
                // Never propagate unhandled exceptions from background recovery loop
            }
        }, CancellationToken.None);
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

    private void RaiseStateUpdated()
    {
        try
        {
            StateUpdated?.Invoke();
        }
        catch
        {
            // Subscriber exceptions must not destabilize AudioRoutingCoordinator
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

        _btManager.DevicesChanged -= ScheduleCoalescedDeviceRefresh;
        _a2dpSinkHost.StateChanged -= ScheduleCoalescedDeviceRefresh;
        _a2dpSinkHost.UnexpectedSourceDisconnected -= OnA2dpSourceDisconnected;

        CancelRecovery();
        StopRouting(userInitiated: true);

        lock (_engineLock)
        {
            if (_engineHandle != IntPtr.Zero)
            {
                // Unregister native device callback BEFORE destroying router so MMDevAPI cannot call into freed delegate
                AudioEngineInterop.scam_engine_register_device_callback(_engineHandle, null, IntPtr.Zero);
                AudioEngineInterop.scam_engine_destroy(_engineHandle);
                _engineHandle = IntPtr.Zero;
            }
            _deviceChangedCallback = null;
        }

        _btManager.Dispose();
        _a2dpSinkHost.Dispose();
        try { _healthRefreshGate.Dispose(); } catch { }
    }
}
