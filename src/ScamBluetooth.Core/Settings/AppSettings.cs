using System.Text.Json;
using System.Text.Json.Serialization;
using ScamBluetooth.Core.Models;

namespace ScamBluetooth.Core.Settings;

public sealed class ModeEndpointPreference
{
    public string? PreferredInputId { get; set; }
    public string? PreferredOutputId { get; set; }
}

public sealed class AppSettings
{
    public OperatingMode LastMode { get; set; } = OperatingMode.BluetoothToPhysical;

    public Dictionary<OperatingMode, ModeEndpointPreference> ModePreferences { get; set; } = new()
    {
        [OperatingMode.BluetoothToPhysical] = new(),
        [OperatingMode.BluetoothToBluetooth] = new(),
        [OperatingMode.PhysicalToBluetooth] = new()
    };

    public uint BufferFrames { get; set; } = 256;
    public uint PreferredSampleRate { get; set; } = 0; // 0 = Native/Auto
    public bool PreferExclusiveMode { get; set; } = false;

    public bool AutoStartWithWindows { get; set; } = true;
    public bool CloseToBackground { get; set; } = true;
    public bool EnableScamBluetoothSpeaker { get; set; } = true;
    public bool AutoResumeStreamOnReconnect { get; set; } = true;
    public DisconnectRecoveryPolicy RecoveryPolicy { get; set; } = DisconnectRecoveryPolicy.AutoReconnect;

    public int WindowWidth { get; set; } = 1280;
    public int WindowHeight { get; set; } = 820;
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _gate = new();
    private readonly string _settingsFilePath;

    public SettingsStore(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _settingsFilePath = customPath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = Path.Combine(appData, "ScamBluetooth");
            Directory.CreateDirectory(dir);
            _settingsFilePath = Path.Combine(dir, "settings.json");
        }
    }

    public string SettingsPath => _settingsFilePath;

    public AppSettings Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_settingsFilePath))
                {
                    var defaults = new AppSettings();
                    Save(defaults);
                    return defaults;
                }

                var json = File.ReadAllText(_settingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                EnsureModesExist(loaded);
                return loaded;
            }
            catch
            {
                return new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            EnsureModesExist(settings);
            var dir = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(_settingsFilePath, json);
        }
    }

    private static void EnsureModesExist(AppSettings s)
    {
        s.ModePreferences ??= new();
        foreach (OperatingMode mode in Enum.GetValues<OperatingMode>())
        {
            if (!s.ModePreferences.ContainsKey(mode))
            {
                s.ModePreferences[mode] = new ModeEndpointPreference();
            }
        }
    }
}
