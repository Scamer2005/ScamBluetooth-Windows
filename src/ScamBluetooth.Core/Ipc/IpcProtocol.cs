using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using ScamBluetooth.Core.Models;
using ScamBluetooth.Core.Settings;

namespace ScamBluetooth.Core.Ipc;

public static class IpcConstants
{
    public const string AudioHostPipeName = "ScamBluetooth.AudioHost.Pipe";
    public const string ServicePipeName = "ScamBluetooth.Service.Pipe";
}

public enum IpcCommandType
{
    GetStatusSnapshot = 0,
    SetMode = 1,
    SelectEndpoints = 2,
    StartStream = 3,
    StopStream = 4,
    ToggleVirtualSpeaker = 5,
    ConnectA2dpSource = 6,
    DisconnectA2dpSource = 7,
    UpdateAudioSettings = 8,
    RefreshDevices = 9,
    ShutdownHost = 10
}

public sealed class IpcRequest
{
    public IpcCommandType Command { get; set; }
    public OperatingMode? Mode { get; set; }
    public string? InputDeviceId { get; set; }
    public string? OutputDeviceId { get; set; }
    public bool? EnableVirtualSpeaker { get; set; }
    public string? TargetBluetoothDeviceId { get; set; }
    public AppSettings? UpdatedSettings { get; set; }
}

public sealed class IpcResponse
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public HostStatusSnapshot? Snapshot { get; set; }
}

public sealed class ServiceHealthReport
{
    public bool ServiceActive { get; set; }
    public bool DriverInstalled { get; set; }
    public bool RootDevicePresent { get; set; }
    public uint PnpProblemCode { get; set; }
    public bool TestSigningEnabled { get; set; }
    public bool BluetoothGatewayServiceRunning { get; set; }
    public bool AudioHostProcessDetected { get; set; }
    public string Message { get; set; } = string.Empty;
}

public static class NamedPipeClientHelper
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task<IpcResponse> SendAudioHostAsync(IpcRequest request, CancellationToken ct = default)
    {
        using var client = new NamedPipeClientStream(".", IpcConstants.AudioHostPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(1200, ct);

        var payload = JsonSerializer.Serialize(request, JsonOptions) + "\n";
        var bytes = Encoding.UTF8.GetBytes(payload);
        await client.WriteAsync(bytes, ct);
        await client.FlushAsync(ct);

        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        var line = await reader.ReadLineAsync(ct);
        if (string.IsNullOrWhiteSpace(line))
        {
            return new IpcResponse { Success = false, ErrorMessage = "Leere IPC-Antwort vom Audio-Host." };
        }

        return JsonSerializer.Deserialize<IpcResponse>(line, JsonOptions)
            ?? new IpcResponse { Success = false, ErrorMessage = "Ungültiges IPC-Antwortformat." };
    }

    public static async Task<ServiceHealthReport?> QueryServiceHealthAsync(CancellationToken ct = default)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", IpcConstants.ServicePipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(600, ct);

            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line)) return null;

            return JsonSerializer.Deserialize<ServiceHealthReport>(line, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
