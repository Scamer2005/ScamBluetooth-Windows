using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using ScamBluetooth.Core.Ipc;
using ScamBluetooth.Core.Models;
using ScamBluetooth.Core.Settings;

namespace ScamBluetooth.App.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly SettingsStore _settingsStore = new();
    private AppSettings _settings;
    private HostStatusSnapshot? _lastSnapshot;
    private bool _suppressSelectionEvents;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<float, float, float, float>? PeaksUpdated;

    public ObservableCollection<AudioEndpointInfo> AvailableInputs { get; } = new();
    public ObservableCollection<AudioEndpointInfo> AvailableOutputs { get; } = new();
    public ObservableCollection<BluetoothDeviceInfo> ExternalBluetoothDevices { get; } = new();

    public MainViewModel()
    {
        _settings = _settingsStore.Load();
    }

    // Navigation
    private string _activeNavSection = "Dashboard";
    public string ActiveNavSection
    {
        get => _activeNavSection;
        set { if (SetField(ref _activeNavSection, value)) NotifyNavVisibility(); }
    }

    public bool IsDashboardVisible => _activeNavSection == "Dashboard";
    public bool IsDevicesVisible => _activeNavSection == "Devices";
    public bool IsVirtualVisible => _activeNavSection == "Virtual";
    public bool IsSettingsVisible => _activeNavSection == "Settings";

    // System & Service Status
    private bool _audioHostConnected;
    public bool AudioHostConnected { get => _audioHostConnected; private set => SetField(ref _audioHostConnected, value); }

    private string _serviceStatusText = "Windows-Dienst: Verbinde...";
    public string ServiceStatusText { get => _serviceStatusText; private set => SetField(ref _serviceStatusText, value); }

    private string _audioHostStatusText = "Audio-Host: Verbinde...";
    public string AudioHostStatusText { get => _audioHostStatusText; private set => SetField(ref _audioHostStatusText, value); }

    private string _driverStatusText = "SysVAD-Treiber: Prüfe...";
    public string DriverStatusText { get => _driverStatusText; private set => SetField(ref _driverStatusText, value); }

    private string _driverBadgeText = "Prüfe PnP- & Test-Signatur-Status...";
    public string DriverBadgeText { get => _driverBadgeText; private set => SetField(ref _driverBadgeText, value); }

    private bool _isDriverReady;
    public bool IsDriverReady { get => _isDriverReady; private set => SetField(ref _isDriverReady, value); }

    // Mode Selection
    private OperatingMode _activeMode = OperatingMode.BluetoothToPhysical;
    public OperatingMode ActiveMode
    {
        get => _activeMode;
        private set
        {
            if (SetField(ref _activeMode, value))
            {
                OnPropertyChanged(nameof(IsBtToPhys));
                OnPropertyChanged(nameof(IsBtToBt));
                OnPropertyChanged(nameof(IsPhysToBt));
                OnPropertyChanged(nameof(ActiveModeDescription));
            }
        }
    }

    public bool IsBtToPhys => ActiveMode == OperatingMode.BluetoothToPhysical;
    public bool IsBtToBt => ActiveMode == OperatingMode.BluetoothToBluetooth;
    public bool IsPhysToBt => ActiveMode == OperatingMode.PhysicalToBluetooth;

    public string ActiveModeDescription => ActiveMode switch
    {
        OperatingMode.BluetoothToPhysical => "Empfängt Bluetooth-Audio (inkl. ScamBluetooth Speaker) und gibt es latenzarm an einen physischen Ausgang aus.",
        OperatingMode.BluetoothToBluetooth => "Routet Audio zwischen zwei unabhängigen Bluetooth-Geräten. Hinweis: Geteilte Adapter-Funkbandbreite erhöht die Funk-Latenz.",
        OperatingMode.PhysicalToBluetooth => "Nimmt physisches Mikrofon-/Line-In- oder virtuelles ScamBluetooth-Input-Audio auf und sendet es an ein Bluetooth-Ausgabegerät.",
        _ => string.Empty
    };

    // Input / Output Selection
    private AudioEndpointInfo? _selectedInput;
    public AudioEndpointInfo? SelectedInput
    {
        get => _selectedInput;
        set
        {
            if (SetField(ref _selectedInput, value) && !_suppressSelectionEvents && value is not null)
            {
                _ = SendEndpointSelectionAsync(value.Id, SelectedOutput?.Id);
            }
        }
    }

    private AudioEndpointInfo? _selectedOutput;
    public AudioEndpointInfo? SelectedOutput
    {
        get => _selectedOutput;
        set
        {
            if (SetField(ref _selectedOutput, value) && !_suppressSelectionEvents && value is not null)
            {
                _ = SendEndpointSelectionAsync(SelectedInput?.Id, value.Id);
            }
        }
    }

    // Stream State & Telemetry
    private bool _isStreaming;
    public bool IsStreaming
    {
        get => _isStreaming;
        private set
        {
            if (SetField(ref _isStreaming, value))
            {
                OnPropertyChanged(nameof(StreamActionLabel));
            }
        }
    }

    public string StreamActionLabel => IsStreaming ? "Übertragung stoppen" : "Übertragung starten";

    private string _streamStateLabel = "Gestoppt";
    public string StreamStateLabel { get => _streamStateLabel; private set => SetField(ref _streamStateLabel, value); }

    private string _captureModeSummary = "Direkter WASAPI-Endpunkt";
    public string CaptureModeSummary { get => _captureModeSummary; private set => SetField(ref _captureModeSummary, value); }

    private string _measuredLatencyText = "0.0 ms [Gemessen]";
    public string MeasuredLatencyText { get => _measuredLatencyText; private set => SetField(ref _measuredLatencyText, value); }

    private string _estimatedBtLatencyText = "0.0 ms [BT Geschätzt]";
    public string EstimatedBtLatencyText { get => _estimatedBtLatencyText; private set => SetField(ref _estimatedBtLatencyText, value); }

    private string _audioFormatSummary = "48.0 kHz · 2 Ch · Natives Format";
    public string AudioFormatSummary { get => _audioFormatSummary; private set => SetField(ref _audioFormatSummary, value); }

    private string _xrunSummary = "0 Underruns · 0 Overruns";
    public string XrunSummary { get => _xrunSummary; private set => SetField(ref _xrunSummary, value); }

    // Virtual Bluetooth Identities
    private bool _virtualSpeakerEnabled = true;
    public bool VirtualSpeakerEnabled { get => _virtualSpeakerEnabled; private set => SetField(ref _virtualSpeakerEnabled, value); }

    private bool _isVirtualSpeakerConnected;
    public bool IsVirtualSpeakerConnected { get => _isVirtualSpeakerConnected; private set => SetField(ref _isVirtualSpeakerConnected, value); }

    private string _virtualSpeakerStatusText = "Initialisiere A2DP Sink...";
    public string VirtualSpeakerStatusText { get => _virtualSpeakerStatusText; private set => SetField(ref _virtualSpeakerStatusText, value); }

    private string _virtualSpeakerRequirementsText = "Prüfe Windows-Build & Bluetooth-Adapter...";
    public string VirtualSpeakerRequirementsText { get => _virtualSpeakerRequirementsText; private set => SetField(ref _virtualSpeakerRequirementsText, value); }

    private string _virtualMicStatusText = "Plattformbedingt nicht verfügbar (Windows HFP-Restriktion)";
    public string VirtualMicStatusText { get => _virtualMicStatusText; private set => SetField(ref _virtualMicStatusText, value); }

    private string _virtualMicReasonText = string.Empty;
    public string VirtualMicReasonText { get => _virtualMicReasonText; private set => SetField(ref _virtualMicReasonText, value); }

    // Virtual Driver Endpoints
    private string _scamInputStatus = "Nicht erkannt";
    public string ScamInputStatus { get => _scamInputStatus; private set => SetField(ref _scamInputStatus, value); }

    private string _scamOutputStatus = "Nicht erkannt";
    public string ScamOutputStatus { get => _scamOutputStatus; private set => SetField(ref _scamOutputStatus, value); }

    // Alerts / Errors
    private string? _alertMessage;
    public string? AlertMessage
    {
        get => _alertMessage;
        private set
        {
            if (SetField(ref _alertMessage, value))
            {
                OnPropertyChanged(nameof(HasAlert));
            }
        }
    }

    public bool HasAlert => !string.IsNullOrWhiteSpace(AlertMessage);

    // Editable Settings Properties
    public uint BufferFrames
    {
        get => _settings.BufferFrames;
        set
        {
            if (_settings.BufferFrames != value)
            {
                _settings.BufferFrames = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(BufferFramesDouble));
                _ = PushSettingsAsync();
            }
        }
    }

    public double BufferFramesDouble
    {
        get => BufferFrames;
        set => BufferFrames = (uint)Math.Clamp(Math.Round(value), 64, 2048);
    }

    public uint PreferredSampleRate
    {
        get => _settings.PreferredSampleRate;
        set { if (_settings.PreferredSampleRate != value) { _settings.PreferredSampleRate = value; OnPropertyChanged(); _ = PushSettingsAsync(); } }
    }

    public bool PreferExclusiveMode
    {
        get => _settings.PreferExclusiveMode;
        set { if (_settings.PreferExclusiveMode != value) { _settings.PreferExclusiveMode = value; OnPropertyChanged(); _ = PushSettingsAsync(); } }
    }

    public bool AutoStartWithWindows
    {
        get => _settings.AutoStartWithWindows;
        set { if (_settings.AutoStartWithWindows != value) { _settings.AutoStartWithWindows = value; OnPropertyChanged(); _ = PushSettingsAsync(); } }
    }

    public bool CloseToBackground
    {
        get => _settings.CloseToBackground;
        set { if (_settings.CloseToBackground != value) { _settings.CloseToBackground = value; OnPropertyChanged(); _ = PushSettingsAsync(); } }
    }

    public bool AutoResumeStreamOnReconnect
    {
        get => _settings.AutoResumeStreamOnReconnect;
        set { if (_settings.AutoResumeStreamOnReconnect != value) { _settings.AutoResumeStreamOnReconnect = value; OnPropertyChanged(); _ = PushSettingsAsync(); } }
    }

    public int RecoveryPolicyIndex
    {
        get => (int)_settings.RecoveryPolicy;
        set
        {
            var policy = (DisconnectRecoveryPolicy)Math.Clamp(value, 0, 2);
            if (_settings.RecoveryPolicy != policy)
            {
                _settings.RecoveryPolicy = policy;
                OnPropertyChanged();
                _ = PushSettingsAsync();
            }
        }
    }

    public bool ShouldCloseToBackground => _settings.CloseToBackground;

    public async Task PollHostAsync()
    {
        try
        {
            var resp = await NamedPipeClientHelper.SendAudioHostAsync(new IpcRequest
            {
                Command = IpcCommandType.GetStatusSnapshot
            });

            if (resp.Success && resp.Snapshot is not null)
            {
                AudioHostConnected = true;
                ApplySnapshot(resp.Snapshot);
            }
        }
        catch
        {
            AudioHostConnected = false;
            AudioHostStatusText = "Audio-Host: Nicht verbunden (Starte Hintergrundkomponente...)";
        }
    }

    public async Task SwitchModeAsync(OperatingMode mode)
    {
        try
        {
            var resp = await NamedPipeClientHelper.SendAudioHostAsync(new IpcRequest
            {
                Command = IpcCommandType.SetMode,
                Mode = mode
            });
            if (resp.Snapshot is not null) ApplySnapshot(resp.Snapshot);
        }
        catch (Exception ex)
        {
            AlertMessage = $"Moduswechsel fehlgeschlagen: {ex.Message}";
        }
    }

    public async Task ToggleStreamAsync()
    {
        try
        {
            var cmd = IsStreaming ? IpcCommandType.StopStream : IpcCommandType.StartStream;
            var resp = await NamedPipeClientHelper.SendAudioHostAsync(new IpcRequest { Command = cmd });
            if (!resp.Success && !string.IsNullOrWhiteSpace(resp.ErrorMessage))
            {
                AlertMessage = resp.ErrorMessage;
            }
            if (resp.Snapshot is not null) ApplySnapshot(resp.Snapshot);
        }
        catch (Exception ex)
        {
            AlertMessage = $"Audio-Host nicht erreichbar: {ex.Message}";
        }
    }

    public async Task ToggleVirtualSpeakerAsync(bool enabled)
    {
        if (enabled == VirtualSpeakerEnabled) return;
        try
        {
            var resp = await NamedPipeClientHelper.SendAudioHostAsync(new IpcRequest
            {
                Command = IpcCommandType.ToggleVirtualSpeaker,
                EnableVirtualSpeaker = enabled
            });
            if (resp.Snapshot is not null) ApplySnapshot(resp.Snapshot);
        }
        catch (Exception ex)
        {
            AlertMessage = ex.Message;
        }
    }

    public async Task DisconnectVirtualSpeakerAsync()
    {
        try
        {
            var resp = await NamedPipeClientHelper.SendAudioHostAsync(new IpcRequest
            {
                Command = IpcCommandType.DisconnectA2dpSource
            });
            if (resp.Snapshot is not null) ApplySnapshot(resp.Snapshot);
        }
        catch (Exception ex)
        {
            AlertMessage = ex.Message;
        }
    }

    public async Task ToggleA2dpByDeviceIdAsync(string deviceId)
    {
        try
        {
            var device = ExternalBluetoothDevices.FirstOrDefault(d => d.DeviceId == deviceId);
            bool shouldDisconnect = device?.IsA2dpSinkOpened == true;
            string targetId = device?.A2dpSinkConnectionId
                ?? (!string.IsNullOrWhiteSpace(device?.BluetoothAddress) ? device.BluetoothAddress : deviceId);

            var resp = await NamedPipeClientHelper.SendAudioHostAsync(new IpcRequest
            {
                Command = shouldDisconnect ? IpcCommandType.DisconnectA2dpSource : IpcCommandType.ConnectA2dpSource,
                TargetBluetoothDeviceId = targetId
            });

            if (!resp.Success && !string.IsNullOrWhiteSpace(resp.ErrorMessage))
            {
                AlertMessage = resp.ErrorMessage;
            }
            if (resp.Snapshot is not null) ApplySnapshot(resp.Snapshot);
        }
        catch (Exception ex)
        {
            AlertMessage = ex.Message;
        }
    }

    public async Task RefreshDevicesAsync()
    {
        try
        {
            var resp = await NamedPipeClientHelper.SendAudioHostAsync(new IpcRequest
            {
                Command = IpcCommandType.RefreshDevices
            });
            if (resp.Snapshot is not null) ApplySnapshot(resp.Snapshot);
        }
        catch (Exception ex)
        {
            AlertMessage = ex.Message;
        }
    }

    public async Task RunDriverSetupAsync()
    {
        try
        {
            var baseDir = AppContext.BaseDirectory;
            var setupExe = Path.Combine(baseDir, "ScamBluetooth.DriverSetup.exe");
            var infPath = Path.Combine(baseDir, "Drivers", "ScamBluetooth.SysVAD.inf");

            if (!File.Exists(setupExe) || !File.Exists(infPath))
            {
                AlertMessage = "ScamBluetooth.DriverSetup.exe oder ScamBluetooth.SysVAD.inf im Installationsordner nicht gefunden.";
                return;
            }

            var proc = Process.Start(new ProcessStartInfo
            {
                FileName = setupExe,
                Arguments = $"--install \"{infPath}\"",
                UseShellExecute = true,
                Verb = "runas"
            });

            if (proc is not null)
            {
                await proc.WaitForExitAsync();
            }

            await RefreshDevicesAsync();
        }
        catch (Exception ex)
        {
            AlertMessage = $"Treiber-Setup konnte nicht gestartet werden: {ex.Message}";
        }
    }

    private async Task SendEndpointSelectionAsync(string? inputId, string? outputId)
    {
        try
        {
            var resp = await NamedPipeClientHelper.SendAudioHostAsync(new IpcRequest
            {
                Command = IpcCommandType.SelectEndpoints,
                InputDeviceId = inputId,
                OutputDeviceId = outputId
            });
            if (resp.Snapshot is not null) ApplySnapshot(resp.Snapshot);
        }
        catch { }
    }

    private async Task PushSettingsAsync()
    {
        _settingsStore.Save(_settings);
        try
        {
            await NamedPipeClientHelper.SendAudioHostAsync(new IpcRequest
            {
                Command = IpcCommandType.UpdateAudioSettings,
                UpdatedSettings = _settings
            });
        }
        catch { }
    }

    private void ApplySnapshot(HostStatusSnapshot snap)
    {
        _lastSnapshot = snap;
        ActiveMode = snap.ActiveMode;

        ServiceStatusText = snap.ServiceRunning ? "Windows-Dienst: Aktiv" : "Windows-Dienst: Nicht installiert / gestoppt";
        AudioHostStatusText = snap.AudioHostRunning ? "Audio-Host: Aktiv (Hintergrund bereit)" : "Audio-Host: Inaktiv";

        IsDriverReady = snap.VirtualDriver.IsDriverInstalled;
        DriverStatusText = snap.VirtualDriver.DiagnosticMessage;
        DriverBadgeText = snap.VirtualDriver.IsDriverInstalled
            ? "SysVAD Aktiv"
            : snap.VirtualDriver.PnpProblemCode == 52
                ? "Code 52 · Test-Signatur prüfen"
                : snap.VirtualDriver.IsRootDeviceCreated
                    ? $"PnP Code {snap.VirtualDriver.PnpProblemCode}"
                    : "Root-Gerät ausstehend";
        ScamInputStatus = snap.VirtualDriver.IsScamInputPresent ? "Aktiv (Render-Endpunkt bereit)" : "Nicht gefunden (Treiber/Test-Signatur erforderlich)";
        ScamOutputStatus = snap.VirtualDriver.IsScamOutputPresent ? "Aktiv (Capture-Endpunkt bereit)" : "Nicht gefunden (Treiber/Test-Signatur erforderlich)";

        VirtualSpeakerEnabled = snap.VirtualSpeaker.IsEnabled;
        IsVirtualSpeakerConnected = snap.VirtualSpeaker.IsReceivingAudio;
        VirtualSpeakerStatusText = snap.VirtualSpeaker.ConnectionStateLabel;
        VirtualSpeakerRequirementsText = snap.VirtualSpeaker.RequirementsSummary;
        VirtualMicStatusText = snap.VirtualMicrophone.StatusLabel;
        VirtualMicReasonText = snap.VirtualMicrophone.TechnicalLimitationReason;

        var tel = snap.Telemetry;
        IsStreaming = tel.State is StreamState.Running or StreamState.Starting;
        StreamStateLabel = tel.StatusMessage;
        CaptureModeSummary = string.IsNullOrWhiteSpace(tel.ActiveSessionInfo)
            ? tel.CaptureModeLabel
            : $"{tel.CaptureModeLabel} · {tel.ActiveSessionInfo}";
        MeasuredLatencyText = $"{tel.MeasuredEngineLatencyMs:0.0} ms [Gemessen] (Buffer: {tel.MeasuredBufferLatencyMs:0.0} ms)";
        EstimatedBtLatencyText = tel.EstimatedBluetoothLatencyMs > 0
            ? $"~{tel.EstimatedBluetoothLatencyMs:0.0} ms [BT Codec Geschätzt]"
            : "0.0 ms [Kein BT-Funkglied]";

        string resampleTag = tel.ResamplingActive ? "Resampling aktiv" : "Natives Format (Zero-Resample)";
        string modeTag = tel.ExclusiveModeActive ? " · WASAPI Exklusiv" : " · WASAPI Shared";
        AudioFormatSummary = $"{tel.InputSampleRate / 1000.0:0.#} kHz → {tel.OutputSampleRate / 1000.0:0.#} kHz · {tel.EffectiveBufferFrames} Frames · {resampleTag}{modeTag}";
        XrunSummary = $"{tel.UnderrunCount} Underruns · {tel.OverrunCount} Overruns · {tel.FramesProcessed:N0} Frames";

        PeaksUpdated?.Invoke(tel.InputPeakLeft, tel.InputPeakRight, tel.OutputPeakLeft, tel.OutputPeakRight);

        AlertMessage = snap.ActiveAlertMessage;

        _suppressSelectionEvents = true;
        try
        {
            var inputs = ModeCapabilityFilter.GetValidInputs(snap.ActiveMode, snap.AllEndpoints, snap.VirtualSpeaker);
            SyncCollection(AvailableInputs, inputs);
            SelectedInput = AvailableInputs.FirstOrDefault(e => e.Id == snap.SelectedInputId) ?? AvailableInputs.FirstOrDefault();

            var outputs = ModeCapabilityFilter.GetValidOutputs(snap.ActiveMode, snap.AllEndpoints, SelectedInput?.Id);
            SyncCollection(AvailableOutputs, outputs);
            SelectedOutput = AvailableOutputs.FirstOrDefault(e => e.Id == snap.SelectedOutputId) ?? AvailableOutputs.FirstOrDefault();

            SyncBluetoothDevices(snap.ExternalBluetoothDevices);
        }
        finally
        {
            _suppressSelectionEvents = false;
        }
    }

    private static void SyncCollection(ObservableCollection<AudioEndpointInfo> target, IReadOnlyList<AudioEndpointInfo> source)
    {
        if (target.Count == source.Count && target.Select(x => x.Id).SequenceEqual(source.Select(x => x.Id)))
        {
            for (int i = 0; i < source.Count; i++)
            {
                if (target[i] != source[i]) target[i] = source[i];
            }
            return;
        }

        target.Clear();
        foreach (var item in source) target.Add(item);
    }

    private void SyncBluetoothDevices(IReadOnlyList<BluetoothDeviceInfo> source)
    {
        if (ExternalBluetoothDevices.Count == source.Count &&
            ExternalBluetoothDevices.Select(x => x.DeviceId).SequenceEqual(source.Select(x => x.DeviceId)))
        {
            for (int i = 0; i < source.Count; i++)
            {
                if (ExternalBluetoothDevices[i] != source[i]) ExternalBluetoothDevices[i] = source[i];
            }
            return;
        }

        ExternalBluetoothDevices.Clear();
        foreach (var d in source) ExternalBluetoothDevices.Add(d);
    }

    private void NotifyNavVisibility()
    {
        OnPropertyChanged(nameof(IsDashboardVisible));
        OnPropertyChanged(nameof(IsDevicesVisible));
        OnPropertyChanged(nameof(IsVirtualVisible));
        OnPropertyChanged(nameof(IsSettingsVisible));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
}
