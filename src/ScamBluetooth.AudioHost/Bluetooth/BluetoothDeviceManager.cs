using System.Collections.Concurrent;
using ScamBluetooth.Core.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;

namespace ScamBluetooth.AudioHost.Bluetooth;

/// <summary>
/// Monitors paired and discoverable Bluetooth devices via WinRT DeviceWatcher,
/// resolves audio profile capabilities (A2DP Source/Sink, HFP, HSP),
/// and strictly separates external devices from ScamBluetooth's own virtual identities.
/// </summary>
public sealed class BluetoothDeviceManager : IDisposable
{
    private static readonly Guid A2dpAudioSourceUuid = Guid.Parse("0000110A-0000-1000-8000-00805F9B34FB");
    private static readonly Guid A2dpAudioSinkUuid   = Guid.Parse("0000110B-0000-1000-8000-00805F9B34FB");
    private static readonly Guid HeadsetUuid         = Guid.Parse("00001108-0000-1000-8000-00805F9B34FB");
    private static readonly Guid HandsFreeUuid       = Guid.Parse("0000111E-0000-1000-8000-00805F9B34FB");
    private static readonly Guid HandsFreeAgUuid     = Guid.Parse("0000111F-0000-1000-8000-00805F9B34FB");

    private readonly ConcurrentDictionary<string, BluetoothDeviceInfo> _devices = new(StringComparer.OrdinalIgnoreCase);
    private DeviceWatcher? _pairedWatcher;
    private DeviceWatcher? _unpairedWatcher;
    private volatile bool _disposed;

    public event Action? DevicesChanged;

    public void Start()
    {
        if (_disposed || _pairedWatcher is not null) return;

        try
        {
            string[] requestedProps =
            {
                "System.Devices.Aep.DeviceAddress",
                "System.Devices.Aep.IsConnected",
                "System.Devices.Aep.IsPaired",
                "System.Devices.Aep.Bluetooth.Le.IsConnectable"
            };

            _pairedWatcher = DeviceInformation.CreateWatcher(
                BluetoothDevice.GetDeviceSelectorFromPairingState(true),
                requestedProps,
                DeviceInformationKind.AssociationEndpoint);

            _pairedWatcher.Added += OnDeviceAddedOrUpdated;
            _pairedWatcher.Updated += OnDeviceUpdated;
            _pairedWatcher.Removed += OnDeviceRemoved;
            _pairedWatcher.Start();

            _unpairedWatcher = DeviceInformation.CreateWatcher(
                BluetoothDevice.GetDeviceSelectorFromPairingState(false),
                requestedProps,
                DeviceInformationKind.AssociationEndpoint);

            _unpairedWatcher.Added += OnDeviceAddedOrUpdated;
            _unpairedWatcher.Updated += OnDeviceUpdated;
            _unpairedWatcher.Removed += OnDeviceRemoved;
            _unpairedWatcher.Start();
        }
        catch
        {
            // Bluetooth radio may be absent or disabled on host system
        }
    }

    public IReadOnlyList<BluetoothDeviceInfo> GetExternalBluetoothAudioDevices()
    {
        return _devices.Values
            .Where(d => d.IsExternalDevice && d.Profiles != BluetoothProfileCapabilities.None)
            .OrderByDescending(d => d.IsConnected)
            .ThenByDescending(d => d.IsPaired)
            .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task RefreshAllAsync()
    {
        if (_disposed) return;

        try
        {
            var paired = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true));
            foreach (var info in paired)
            {
                if (_disposed) break;
                await InspectAndStoreDeviceAsync(info.Id, info.Name, isPairedHint: true);
            }
            RaiseDevicesChanged();
        }
        catch
        {
            // Ignore transient WinRT Bluetooth discovery failures
        }
    }

    private async void OnDeviceAddedOrUpdated(DeviceWatcher sender, DeviceInformation info)
    {
        try
        {
            if (_disposed || info is null) return;
            await InspectAndStoreDeviceAsync(info.Id, info.Name, info.Pairing?.IsPaired ?? false);
            RaiseDevicesChanged();
        }
        catch
        {
            // Never allow exceptions to escape async void WinRT event callbacks
        }
    }

    private async void OnDeviceUpdated(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        try
        {
            if (_disposed || update is null) return;
            if (_devices.TryGetValue(update.Id, out var existing))
            {
                await InspectAndStoreDeviceAsync(update.Id, existing.Name, existing.IsPaired);
                RaiseDevicesChanged();
            }
        }
        catch
        {
            // Never allow exceptions to escape async void WinRT event callbacks
        }
    }

    private void OnDeviceRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        try
        {
            if (_disposed || update is null) return;
            if (_devices.TryRemove(update.Id, out _))
            {
                RaiseDevicesChanged();
            }
        }
        catch
        {
            // Never allow exceptions to escape WinRT event callbacks
        }
    }

    private async Task InspectAndStoreDeviceAsync(string deviceId, string fallbackName, bool isPairedHint)
    {
        try
        {
            if (_disposed || string.IsNullOrWhiteSpace(deviceId)) return;

            // Filter out any loopback / local virtual identity marker to prevent self-listing
            if (IsOwnVirtualIdentityName(fallbackName))
            {
                _devices.TryRemove(deviceId, out _);
                return;
            }

            using var btDevice = await BluetoothDevice.FromIdAsync(deviceId);
            if (btDevice is null || _disposed) return;

            var name = string.IsNullOrWhiteSpace(btDevice.Name) ? fallbackName : btDevice.Name;
            if (IsOwnVirtualIdentityName(name))
            {
                _devices.TryRemove(deviceId, out _);
                return;
            }

            var caps = BluetoothProfileCapabilities.None;
            try
            {
                var rfcommResult = await btDevice.GetRfcommServicesAsync(BluetoothCacheMode.Cached);
                foreach (var svc in rfcommResult.Services)
                {
                    var uuid = svc.ServiceId.Uuid;
                    if (uuid == A2dpAudioSourceUuid) caps |= BluetoothProfileCapabilities.A2dpSource;
                    else if (uuid == A2dpAudioSinkUuid) caps |= BluetoothProfileCapabilities.A2dpSink;
                    else if (uuid == HandsFreeUuid) caps |= BluetoothProfileCapabilities.HfpHandsFree;
                    else if (uuid == HandsFreeAgUuid) caps |= BluetoothProfileCapabilities.HfpAudioGateway;
                    else if (uuid == HeadsetUuid) caps |= BluetoothProfileCapabilities.Headset;
                }
            }
            catch
            {
                // Device may be unpaired/unreachable; inspect ClassOfDevice Audio major/minor flags
            }

            // Fallback classification from Bluetooth ClassOfDevice Audio/Video bitmasks
            var cod = btDevice.ClassOfDevice;
            if (caps == BluetoothProfileCapabilities.None &&
                cod.MajorClass == BluetoothMajorClass.AudioVideo)
            {
                caps = cod.MinorClass switch
                {
                    BluetoothMinorClass.AudioVideoHandsFree or BluetoothMinorClass.AudioVideoWearableHeadset =>
                        BluetoothProfileCapabilities.A2dpSink | BluetoothProfileCapabilities.HfpHandsFree,
                    BluetoothMinorClass.AudioVideoLoudspeaker or BluetoothMinorClass.AudioVideoHeadphones =>
                        BluetoothProfileCapabilities.A2dpSink,
                    BluetoothMinorClass.AudioVideoPortableAudio =>
                        BluetoothProfileCapabilities.A2dpSource | BluetoothProfileCapabilities.A2dpSink,
                    _ => BluetoothProfileCapabilities.A2dpSink
                };
            }

            var classification = DetermineClassification(caps);
            var formattedAddr = FormatBluetoothAddress(btDevice.BluetoothAddress);
            bool connected = btDevice.ConnectionStatus == BluetoothConnectionStatus.Connected;
            bool paired = isPairedHint || btDevice.DeviceInformation?.Pairing?.IsPaired == true;

            var model = new BluetoothDeviceInfo(
                btDevice.DeviceId,
                name,
                formattedAddr,
                paired,
                connected,
                caps,
                classification,
                null);

            _devices[deviceId] = model;
        }
        catch
        {
            // Ignore transient WinRT enumeration failures for disappearing radios/devices
        }
    }

    private void RaiseDevicesChanged()
    {
        try
        {
            if (!_disposed)
            {
                DevicesChanged?.Invoke();
            }
        }
        catch
        {
            // Subscriber exceptions must not crash WinRT watcher callbacks
        }
    }

    private static bool IsOwnVirtualIdentityName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return name.Contains("ScamBluetooth Speaker", StringComparison.OrdinalIgnoreCase)
            || name.Contains("ScamBluetooth Microphone", StringComparison.OrdinalIgnoreCase)
            || name.Contains("ScamBluetooth Input", StringComparison.OrdinalIgnoreCase)
            || name.Contains("ScamBluetooth Output", StringComparison.OrdinalIgnoreCase);
    }

    private static BluetoothDeviceClassification DetermineClassification(BluetoothProfileCapabilities caps)
    {
        bool hasSink = caps.HasFlag(BluetoothProfileCapabilities.A2dpSink)
                    || caps.HasFlag(BluetoothProfileCapabilities.HfpHandsFree)
                    || caps.HasFlag(BluetoothProfileCapabilities.Headset);
        bool hasSource = caps.HasFlag(BluetoothProfileCapabilities.A2dpSource)
                      || caps.HasFlag(BluetoothProfileCapabilities.HfpAudioGateway);

        if (hasSink && hasSource) return BluetoothDeviceClassification.ExternalDualRole;
        if (hasSource) return BluetoothDeviceClassification.ExternalAudioSource;
        return BluetoothDeviceClassification.ExternalAudioOutput;
    }

    private static string FormatBluetoothAddress(ulong addr)
    {
        if (addr == 0) return "00:00:00:00:00:00";
        var bytes = BitConverter.GetBytes(addr);
        return $"{bytes[5]:X2}:{bytes[4]:X2}:{bytes[3]:X2}:{bytes[2]:X2}:{bytes[1]:X2}:{bytes[0]:X2}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_pairedWatcher is not null)
        {
            try
            {
                _pairedWatcher.Added -= OnDeviceAddedOrUpdated;
                _pairedWatcher.Updated -= OnDeviceUpdated;
                _pairedWatcher.Removed -= OnDeviceRemoved;
                _pairedWatcher.Stop();
            }
            catch { }
            _pairedWatcher = null;
        }

        if (_unpairedWatcher is not null)
        {
            try
            {
                _unpairedWatcher.Added -= OnDeviceAddedOrUpdated;
                _unpairedWatcher.Updated -= OnDeviceUpdated;
                _unpairedWatcher.Removed -= OnDeviceRemoved;
                _unpairedWatcher.Stop();
            }
            catch { }
            _unpairedWatcher = null;
        }
    }
}
