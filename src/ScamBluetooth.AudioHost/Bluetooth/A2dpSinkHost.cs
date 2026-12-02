using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using ScamBluetooth.Core.Models;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Media.Audio;

namespace ScamBluetooth.AudioHost.Bluetooth;

/// <summary>
/// Manages the two virtual Bluetooth identities requested by ScamBluetooth:
/// 1. ScamBluetooth Speaker (A2DP Sink) -> Implemented natively via Windows.Media.Audio.AudioPlaybackConnection.
///    Operates in passive listener mode (StartAsync) until the user explicitly opens/closes a source stream in UI.
/// 2. ScamBluetooth Microphone (HFP HF peripheral) -> Transparently reports Windows platform limitation
///    (Windows inbox BTAGService / BthEnum.sys blocks 3rd-party HFP Hands-Free Unit peripheral hosting).
/// </summary>
public sealed class A2dpSinkHost : IDisposable
{
    private static readonly Regex HexMacRegex = new(@"(?:[0-9a-fA-F]{2}[:\-]?){5}[0-9a-fA-F]{2}", RegexOptions.Compiled);

    private sealed class SinkEntry
    {
        public string ConnectionId { get; }
        public string DeviceName { get; set; }
        public string NormalizedMac { get; set; }
        public AudioPlaybackConnection Connection { get; set; }
        public bool IsStarted { get; set; }
        public volatile bool IsDisposed;

        public SinkEntry(string connectionId, string deviceName, string normalizedMac, AudioPlaybackConnection connection)
        {
            ConnectionId = connectionId;
            DeviceName = deviceName;
            NormalizedMac = normalizedMac;
            Connection = connection;
        }

        public bool SafeIsOpened()
        {
            if (IsDisposed) return false;
            try
            {
                return Connection.State == AudioPlaybackConnectionState.Opened;
            }
            catch
            {
                return false;
            }
        }
    }

    private readonly ConcurrentDictionary<string, SinkEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private DeviceWatcher? _watcher;
    private volatile bool _enabled;
    private volatile bool _disposed;
    private volatile bool _userInitiatedClose;
    private volatile string? _activeSourceDeviceId;
    private volatile string? _activeSourceName;
    private volatile string? _lastError;
    private readonly bool _isSupported;
    private volatile bool _isBluetoothRadioActive = true;
    private Radio? _btRadio;

    public event Action? StateChanged;
    public event Action<string>? UnexpectedSourceDisconnected;

    public A2dpSinkHost()
    {
        // AudioPlaybackConnection requires Windows 10 Version 2004 (Build 19041) or newer
        _isSupported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
    }

    public uint CurrentHostProcessId => (uint)Environment.ProcessId;

    public async Task SetEnabledAsync(bool enable)
    {
        if (_disposed) return;

        if (!_isSupported)
        {
            _enabled = false;
            _lastError = "AudioPlaybackConnection erfordert mindestens Windows 10 Version 2004 (Build 19041).";
            RaiseStateChanged();
            return;
        }

        await ProbeBluetoothRadioAsync();

        try
        {
            await _lifecycleGate.WaitAsync();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            if (_disposed) return;

            if (_enabled == enable)
            {
                return;
            }

            _enabled = enable;
            _lastError = null;

            if (_enabled)
            {
                StartWatcherCore();
            }
            else
            {
                StopAllConnectionsCore();
            }
        }
        finally
        {
            ReleaseGateSafely();
        }

        RaiseStateChanged();
    }

    public async Task RefreshAsync()
    {
        if (_disposed) return;
        await ProbeBluetoothRadioAsync();
        if (!_enabled || !_isSupported || _disposed) return;

        try
        {
            await _lifecycleGate.WaitAsync();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            await RefreshCoreAsync();
        }
        finally
        {
            ReleaseGateSafely();
        }

        RaiseStateChanged();
    }

    private async Task RefreshCoreAsync()
    {
        if (!_enabled || !_isSupported || _disposed) return;

        try
        {
            var found = await DeviceInformation.FindAllAsync(AudioPlaybackConnection.GetDeviceSelector());
            foreach (var info in found)
            {
                if (_disposed || !_enabled) break;
                await EnsureListenerRegisteredCoreAsync(info);
            }
        }
        catch (Exception ex)
        {
            _lastError = $"Fehler beim Aktualisieren der A2DP-Sink-Ziele: {ex.Message}";
        }
    }

    public async Task<(bool ok, string? error)> ConnectSourceAsync(string deviceIdOrMac)
    {
        if (_disposed)
        {
            return (false, "AudioHost wird beendet.");
        }

        if (!_isSupported)
        {
            _lastError = "AudioPlaybackConnection erfordert mindestens Windows 10 Version 2004 (Build 19041).";
            RaiseStateChanged();
            return (false, _lastError);
        }

        if (!_enabled)
        {
            _lastError = "ScamBluetooth Speaker ist deaktiviert. Bitte zuerst einschalten.";
            RaiseStateChanged();
            return (false, _lastError);
        }

        await ProbeBluetoothRadioAsync();
        if (!_isBluetoothRadioActive)
        {
            _lastError = "Bluetooth-Adapter ist ausgeschaltet oder nicht verfügbar.";
            RaiseStateChanged();
            return (false, _lastError);
        }

        try
        {
            await _lifecycleGate.WaitAsync();
        }
        catch (ObjectDisposedException)
        {
            return (false, "AudioHost wird beendet.");
        }

        (bool ok, string? error) result;
        try
        {
            if (_disposed || !_enabled)
            {
                return (false, "ScamBluetooth Speaker ist deaktiviert.");
            }

            var entry = FindMatchingEntry(deviceIdOrMac, preferredName: null);
            if (entry is null)
            {
                await RefreshCoreAsync();
                entry = FindMatchingEntry(deviceIdOrMac, preferredName: null);
            }

            if (entry is null || entry.IsDisposed)
            {
                _lastError = "Kein aktives A2DP-AudioPlaybackConnection-Ziel für dieses Gerät gefunden. Stellen Sie sicher, dass das Gerät in Windows gekoppelt ist.";
                result = (false, _lastError);
            }
            else
            {
                try
                {
                    if (!entry.IsStarted)
                    {
                        await entry.Connection.StartAsync();
                        entry.IsStarted = true;
                    }

                    if (entry.SafeIsOpened())
                    {
                        _activeSourceDeviceId = entry.ConnectionId;
                        _activeSourceName = entry.DeviceName;
                        _lastError = null;
                        result = (true, null);
                    }
                    else
                    {
                        var openResult = await entry.Connection.OpenAsync();
                        if (openResult.Status == AudioPlaybackConnectionOpenResultStatus.Success)
                        {
                            _activeSourceDeviceId = entry.ConnectionId;
                            _activeSourceName = entry.DeviceName;
                            _lastError = null;
                            result = (true, null);
                        }
                        else
                        {
                            _lastError = openResult.Status switch
                            {
                                AudioPlaybackConnectionOpenResultStatus.DeniedBySystem =>
                                    $"A2DP-Verbindung durch Windows abgelehnt ({entry.DeviceName}). Möglicherweise sendet das Gerät derzeit kein A2DP oder ist belegt.",
                                AudioPlaybackConnectionOpenResultStatus.RequestTimedOut =>
                                    $"Zeitüberschreitung beim Öffnen der A2DP-Verbindung zu {entry.DeviceName}. Ist Bluetooth auf dem Quellgerät aktiv?",
                                AudioPlaybackConnectionOpenResultStatus.UnknownFailure when openResult.ExtendedError is not null =>
                                    $"A2DP-Sink-Verbindung fehlgeschlagen: {openResult.ExtendedError.Message}",
                                _ => $"A2DP-Sink-Verbindung fehlgeschlagen: {openResult.Status}"
                            };
                            result = (false, _lastError);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _lastError = $"Fehler beim Öffnen der A2DP-Sink-Verbindung: {ex.Message}";
                    result = (false, _lastError);
                }
            }
        }
        finally
        {
            ReleaseGateSafely();
        }

        RaiseStateChanged();
        return result;
    }

    public async Task DisconnectSourceAsync(string? deviceIdOrMac = null)
    {
        if (_disposed) return;

        try
        {
            await _lifecycleGate.WaitAsync();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            SinkEntry? target = string.IsNullOrWhiteSpace(deviceIdOrMac)
                ? (_activeSourceDeviceId is not null && _entries.TryGetValue(_activeSourceDeviceId, out var active) ? active : null)
                : FindMatchingEntry(deviceIdOrMac, preferredName: null);

            if (target is null)
            {
                _activeSourceDeviceId = null;
                _activeSourceName = null;
            }
            else
            {
                _userInitiatedClose = true;
                try
                {
                    var connId = target.ConnectionId;
                    var name = target.DeviceName;
                    var mac = target.NormalizedMac;

                    DisposeEntrySafely(target);

                    if (_activeSourceDeviceId == connId)
                    {
                        _activeSourceDeviceId = null;
                        _activeSourceName = null;
                    }

                    // Re-create passive listener right away so the device stays ready ("Nur lauschen")
                    if (_enabled && !_disposed)
                    {
                        var fresh = AudioPlaybackConnection.TryCreateFromId(connId);
                        if (fresh is not null)
                        {
                            var newEntry = new SinkEntry(connId, name, mac, fresh);
                            WireConnectionEvents(newEntry);
                            _entries[connId] = newEntry;
                            try
                            {
                                await fresh.StartAsync();
                                newEntry.IsStarted = true;
                            }
                            catch (Exception ex)
                            {
                                _lastError = ex.Message;
                            }
                        }
                        else
                        {
                            _entries.TryRemove(connId, out _);
                        }
                    }
                    else
                    {
                        _entries.TryRemove(connId, out _);
                    }
                }
                finally
                {
                    _userInitiatedClose = false;
                }
            }
        }
        finally
        {
            ReleaseGateSafely();
        }

        RaiseStateChanged();
    }

    public (bool isAvailable, bool isOpened, string? connectionId) GetDeviceSinkState(string bluetoothAddress, string deviceName)
    {
        var match = FindMatchingEntry(bluetoothAddress, deviceName);
        if (match is null || match.IsDisposed) return (false, false, null);
        return (match.IsStarted, match.SafeIsOpened(), match.ConnectionId);
    }

    public VirtualSpeakerStatus GetSpeakerStatus()
    {
        SinkEntry? openedEntry = null;
        int listeningCount = 0;

        foreach (var entry in _entries.Values)
        {
            if (entry.IsDisposed) continue;
            if (entry.IsStarted) listeningCount++;
            if (openedEntry is null && entry.SafeIsOpened())
            {
                openedEntry = entry;
            }
        }

        if (openedEntry is not null)
        {
            _activeSourceDeviceId = openedEntry.ConnectionId;
            _activeSourceName = openedEntry.DeviceName;
        }

        bool receiving = openedEntry is not null;
        string? activeId = _activeSourceDeviceId;
        string? activeName = _activeSourceName;
        string? errMsg = _lastError;

        string label = !_isSupported
            ? "Nicht unterstützt (OS < Win10 2004 / Build 19041)"
            : !_isBluetoothRadioActive
                ? "Bluetooth-Adapter deaktiviert oder nicht erkannt"
                : !_enabled
                    ? "Deaktiviert"
                    : receiving
                        ? $"Aktiv · Empfängt A2DP von {activeName ?? "Bluetooth-Quelle"}"
                        : listeningCount > 0
                            ? $"Lauscht passiv ({listeningCount} Quelle(n) bereit · Öffnen per Klick)"
                            : "Lauscht · Noch keine gekoppelte A2DP-Quelle erkannt";

        string reqs = _isSupported
            ? (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348)
                ? "Windows 10 21H1+ / Windows 11 · AudioPlaybackConnection + Process/Endpoint-Loopback bereit"
                : "Windows 10 2004+ · AudioPlaybackConnection + Endpoint-Loopback bereit")
            : "Erforderlich: Windows 10 Build 19041+ & aktiver Bluetooth-Adapter mit A2DP-Unterstützung";

        return new VirtualSpeakerStatus(
            _enabled,
            _isSupported,
            _isBluetoothRadioActive,
            receiving,
            listeningCount,
            activeId,
            activeName,
            label,
            reqs,
            errMsg);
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

    private async Task ProbeBluetoothRadioAsync()
    {
        try
        {
            var radios = await Radio.GetRadiosAsync();
            var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (bt is not null)
            {
                if (_btRadio is null)
                {
                    _btRadio = bt;
                    _btRadio.StateChanged += OnBluetoothRadioStateChanged;
                }
                _isBluetoothRadioActive = bt.State == RadioState.On;
            }
            else
            {
                _isBluetoothRadioActive = false;
            }
        }
        catch
        {
            // Some enterprise/VM environments block Radio.GetRadiosAsync; keep watcher authoritative
        }
    }

    private void OnBluetoothRadioStateChanged(Radio sender, object args)
    {
        try
        {
            if (_disposed) return;
            _isBluetoothRadioActive = sender.State == RadioState.On;
            RaiseStateChanged();
        }
        catch
        {
            // Protect WinRT radio callback
        }
    }

    private void StartWatcherCore()
    {
        if (_watcher is not null || _disposed) return;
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
        try
        {
            if (_disposed || !_enabled || info is null) return;
            await EnsureListenerRegisteredAsync(info);
            RaiseStateChanged();
        }
        catch
        {
            // Never allow exceptions to escape async void WinRT DeviceWatcher callbacks
        }
    }

    private async Task EnsureListenerRegisteredAsync(DeviceInformation info)
    {
        if (_disposed || !_enabled) return;

        try
        {
            await _lifecycleGate.WaitAsync();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            await EnsureListenerRegisteredCoreAsync(info);
        }
        finally
        {
            ReleaseGateSafely();
        }
    }

    private async Task EnsureListenerRegisteredCoreAsync(DeviceInformation info)
    {
        if (_disposed || !_enabled || string.IsNullOrWhiteSpace(info.Id)) return;

        if (_entries.TryGetValue(info.Id, out var existing) && !existing.IsDisposed)
        {
            if (!string.IsNullOrWhiteSpace(info.Name))
            {
                existing.DeviceName = info.Name;
            }
            return;
        }

        var connection = AudioPlaybackConnection.TryCreateFromId(info.Id);
        if (connection is null) return;

        var name = string.IsNullOrWhiteSpace(info.Name) ? "Bluetooth-Audioquelle" : info.Name;
        var mac = NormalizeMac(info.Id);
        var entry = new SinkEntry(info.Id, name, mac, connection);
        WireConnectionEvents(entry);

        // Store entry BEFORE calling StartAsync and keep it alive even while Closed ("Nur lauschen")
        _entries[info.Id] = entry;

        try
        {
            await connection.StartAsync();
            entry.IsStarted = true;
            _lastError = null;
        }
        catch (Exception ex)
        {
            _lastError = $"A2DP-Listener für {name} konnte nicht gestartet werden: {ex.Message}";
        }
    }

    private void WireConnectionEvents(SinkEntry entry)
    {
        entry.Connection.StateChanged += (s, _) =>
        {
            try
            {
                if (_disposed || entry.IsDisposed) return;

                var state = s.State;
                if (state == AudioPlaybackConnectionState.Opened)
                {
                    _activeSourceDeviceId = entry.ConnectionId;
                    _activeSourceName = entry.DeviceName;
                    _lastError = null;
                }
                else if (state == AudioPlaybackConnectionState.Closed && _activeSourceDeviceId == entry.ConnectionId)
                {
                    var disconnectedName = _activeSourceName ?? entry.DeviceName;
                    _activeSourceDeviceId = null;
                    _activeSourceName = null;

                    if (!_userInitiatedClose && _enabled && !_disposed)
                    {
                        _lastError = $"Bluetooth-Verbindung zu '{disconnectedName}' wurde getrennt.";
                        RaiseUnexpectedSourceDisconnected(disconnectedName);
                    }
                }

                RaiseStateChanged();
            }
            catch
            {
                // Connection may be disposing concurrently; ignore transient ObjectDisposedException / COMException
            }
        };
    }

    private void OnSinkTargetRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        try
        {
            if (_disposed || update is null) return;

            if (_entries.TryRemove(update.Id, out var entry))
            {
                DisposeEntrySafely(entry);
                if (_activeSourceDeviceId == update.Id)
                {
                    var name = _activeSourceName ?? entry.DeviceName;
                    _activeSourceDeviceId = null;
                    _activeSourceName = null;
                    if (!_userInitiatedClose && !_disposed)
                    {
                        _lastError = $"Bluetooth-Gerät '{name}' entfernt oder nicht mehr erreichbar.";
                        RaiseUnexpectedSourceDisconnected(name);
                    }
                }
            }

            RaiseStateChanged();
        }
        catch
        {
            // Guard WinRT DeviceWatcher callback
        }
    }

    private SinkEntry? FindMatchingEntry(string? idOrMac, string? preferredName)
    {
        if (!string.IsNullOrWhiteSpace(idOrMac) && _entries.TryGetValue(idOrMac, out var direct) && !direct.IsDisposed)
        {
            return direct;
        }

        var normalizedNeedle = NormalizeMac(idOrMac);
        if (!string.IsNullOrEmpty(normalizedNeedle))
        {
            var byMac = _entries.Values.FirstOrDefault(e =>
                !e.IsDisposed &&
                !string.IsNullOrEmpty(e.NormalizedMac) &&
                string.Equals(e.NormalizedMac, normalizedNeedle, StringComparison.OrdinalIgnoreCase));
            if (byMac is not null) return byMac;
        }

        if (!string.IsNullOrWhiteSpace(preferredName))
        {
            var byName = _entries.Values.FirstOrDefault(e =>
                !e.IsDisposed &&
                (e.DeviceName.Contains(preferredName, StringComparison.OrdinalIgnoreCase) ||
                 preferredName.Contains(e.DeviceName, StringComparison.OrdinalIgnoreCase)));
            if (byName is not null) return byName;
        }

        return null;
    }

    private static string NormalizeMac(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var matches = HexMacRegex.Matches(text);
        if (matches.Count == 0) return string.Empty;
        // Remote device MAC is typically the last MAC token in Bluetooth AEP/BTHENUM IDs
        var raw = matches[^1].Value;
        return raw.Replace(":", string.Empty).Replace("-", string.Empty).ToUpperInvariant();
    }

    private void StopAllConnectionsCore()
    {
        if (_watcher is not null)
        {
            try
            {
                _watcher.Added -= OnSinkTargetAdded;
                _watcher.Removed -= OnSinkTargetRemoved;
                _watcher.Stop();
            }
            catch { }
            _watcher = null;
        }

        _userInitiatedClose = true;
        try
        {
            foreach (var kv in _entries)
            {
                DisposeEntrySafely(kv.Value);
            }
            _entries.Clear();
            _activeSourceDeviceId = null;
            _activeSourceName = null;
        }
        finally
        {
            _userInitiatedClose = false;
        }
    }

    private static void DisposeEntrySafely(SinkEntry entry)
    {
        entry.IsDisposed = true;
        try
        {
            entry.Connection.Dispose();
        }
        catch { }
    }

    private void ReleaseGateSafely()
    {
        try
        {
            _lifecycleGate.Release();
        }
        catch (ObjectDisposedException) { }
    }

    private void RaiseStateChanged()
    {
        try
        {
            if (!_disposed)
            {
                StateChanged?.Invoke();
            }
        }
        catch { }
    }

    private void RaiseUnexpectedSourceDisconnected(string name)
    {
        try
        {
            if (!_disposed)
            {
                UnexpectedSourceDisconnected?.Invoke(name);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_btRadio is not null)
        {
            try { _btRadio.StateChanged -= OnBluetoothRadioStateChanged; } catch { }
            _btRadio = null;
        }

        StopAllConnectionsCore();
        try { _lifecycleGate.Dispose(); } catch { }
    }
}
