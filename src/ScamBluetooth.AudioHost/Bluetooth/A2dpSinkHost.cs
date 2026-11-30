using System.Collections.Concurrent;
using System.Diagnostics;
using ScamBluetooth.Core.Models;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;

namespace ScamBluetooth.AudioHost.Bluetooth;

/// <summary>
/// Manages the two virtual Bluetooth identities requested by ScamBluetooth:
/// 1. ScamBluetooth Speaker (A2DP Sink) -> Implemented natively via Windows.Media.Audio.AudioPlaybackConnection.
/// 2. ScamBluetooth Microphone (HFP HF peripheral) -> Transparently reports Windows platform limitation
///    (Windows inbox BTAGService / BthEnum.sys blocks 3rd-party HFP Hands-Free Unit peripheral hosting).
/// </summary>
public sealed class A2dpSinkHost : IDisposable
{
    private readonly ConcurrentDictionary<string, AudioPlaybackConnection> _connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _deviceNames = new(StringComparer.OrdinalIgnoreCase);
    private DeviceWatcher? _watcher;
    private bool _enabled;
    private bool _disposed;
    private string? _activeSourceDeviceId;
    private string? _activeSourceName;
    private string? _lastError;
    private bool _isSupported;

    public event Action? StateChanged;

    public A2dpSinkHost()
    {
        // AudioPlaybackConnection requires Windows 10 Build 19041 (2004) or newer
        _isSupported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
    }

    public uint CurrentHostProcessId => (uint)Environment.ProcessId;

    public async Task SetEnabledAsync(bool enable)
    {
        if (!_isSupported)
        {
            _enabled = false;
            _lastError = "AudioPlaybackConnection erfordert mindestens Windows 10 Version 2004 (Build 19041).";
            StateChanged?.Invoke();
            return;
        }

        if (_enabled == enable) return;
        _enabled = enable;
        _lastError = null;

        if (_enabled)
        {
            StartWatcher();
        }
        else
        {
            StopAllConnections();
        }

        StateChanged?.Invoke();
        await Task.CompletedTask;
    }

    public async Task ConnectSourceAsync(string deviceId)
    {
        if (!_enabled || !_isSupported) return;

        if (_connections.TryGetValue(deviceId, out var conn))
        {
            try
            {
                var openResult = await conn.OpenAsync();
                if (openResult.Status == AudioPlaybackConnectionOpenResultStatus.Success)
                {
                    _activeSourceDeviceId = deviceId;
                    _deviceNames.TryGetValue(deviceId, out _activeSourceName);
                    _lastError = null;
                }
                else
                {
                    _lastError = $"A2DP-Sink-Verbindung fehlgeschlagen: {openResult.Status}";
                }
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
            }
            StateChanged?.Invoke();
        }
    }

    public void DisconnectActiveSource()
    {
        if (_activeSourceDeviceId is not null &&
            _connections.TryRemove(_activeSourceDeviceId, out var conn))
        {
            try { conn.Dispose(); } catch { }
        }
        _activeSourceDeviceId = null;
        _activeSourceName = null;
        StateChanged?.Invoke();
    }

    public VirtualSpeakerStatus GetSpeakerStatus()
    {
        bool receiving = _connections.Values.Any(c => c.State == AudioPlaybackConnectionState.Opened);
        string label = !_isSupported
            ? "Nicht unterstützt (OS < Win10 2004)"
            : !_enabled
                ? "Deaktiviert"
                : receiving
                    ? $"Aktiv · Empfängt von {_activeSourceName ?? "Bluetooth-Quelle"}"
                    : $"Bereit (A2DP Sink wartet · {_connections.Count} gekoppelte Quellen)";

        return new VirtualSpeakerStatus(
            _enabled,
            _isSupported,
            receiving,
            _activeSourceDeviceId,
            _activeSourceName,
            label,
            _lastError);
    }

    public static VirtualMicrophoneStatus GetMicrophoneStatus()
    {
        return new VirtualMicrophoneStatus(
            IsEnabledRequested: false,
            IsPlatformSupported: false,
            StatusLabel: "Plattformbedingt nicht verfügbar (Windows HFP-Restriktion)",
            TechnicalLimitationReason:
                "Windows 10/11 unterstützt nativ ausschließlich die HFP-Audio-Gateway-Rolle (BTAGService -> externes Headset). " +
                "Der Windows-Bluetooth-Stack (BthEnum.sys / BthHFAud) stellt Drittanbieter-Apps keine API bereit, um sich selbst " +
                "gegenüber einem Smartphone als Bluetooth-Mikrofon (HFP Hands-Free Unit) auszugeben. Es wird keine Pseudo-Verbindung simuliert.");
    }

    private void StartWatcher()
    {
        if (_watcher is not null) return;
        try
        {
            var selector = AudioPlaybackConnection.GetDeviceSelector();
            _watcher = DeviceInformation.CreateWatcher(selector);
            _watcher.Added += OnSinkTargetAdded;
            _watcher.Removed += OnSinkTargetRemoved;
            _watcher.Start();
        }
        catch (Exception ex)
        {
            _lastError = $"A2DP Sink Watcher konnte nicht gestartet werden: {ex.Message}";
        }
    }

    private async void OnSinkTargetAdded(DeviceWatcher sender, DeviceInformation info)
    {
        if (_disposed || !_enabled) return;
        try
        {
            _deviceNames[info.Id] = info.Name;
            var connection = AudioPlaybackConnection.TryCreateFromId(info.Id);
            if (connection is null) return;

            connection.StateChanged += (s, _) =>
            {
                if (s.State == AudioPlaybackConnectionState.Opened)
                {
                    _activeSourceDeviceId = info.Id;
                    _activeSourceName = info.Name;
                }
                else if (_activeSourceDeviceId == info.Id && s.State == AudioPlaybackConnectionState.Closed)
                {
                    _activeSourceDeviceId = null;
                    _activeSourceName = null;
                }
                StateChanged?.Invoke();
            };

            await connection.StartAsync();
            var openResult = await connection.OpenAsync();
            if (openResult.Status == AudioPlaybackConnectionOpenResultStatus.Success)
            {
                _connections[info.Id] = connection;
            }
            else
            {
                connection.Dispose();
            }
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
        }
        StateChanged?.Invoke();
    }

    private void OnSinkTargetRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        if (_connections.TryRemove(update.Id, out var conn))
        {
            try { conn.Dispose(); } catch { }
        }
        if (_activeSourceDeviceId == update.Id)
        {
            _activeSourceDeviceId = null;
            _activeSourceName = null;
        }
        StateChanged?.Invoke();
    }

    private void StopAllConnections()
    {
        try { _watcher?.Stop(); } catch { }
        _watcher = null;

        foreach (var kv in _connections)
        {
            try { kv.Value.Dispose(); } catch { }
        }
        _connections.Clear();
        _activeSourceDeviceId = null;
        _activeSourceName = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopAllConnections();
    }
}
