using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ScamBluetooth.Core.Ipc;

namespace ScamBluetooth.Service;

/// <summary>
/// Session-0 Windows Service responsible for privileged system supervision:
/// - Monitors ScamBluetooth.SysVAD PnP driver presence
/// - Monitors Windows Bluetooth Audio Gateway Service (BTAGService)
/// - Detects interactive AudioHost availability without violating Windows Session-0 Audio Isolation
/// </summary>
public sealed class ScamBluetoothWorker : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ILogger<ScamBluetoothWorker> _logger;
    private ServiceHealthReport _latestHealth = new()
    {
        ServiceActive = true,
        Message = "Initialisierung..."
    };

    public ScamBluetoothWorker(ILogger<ScamBluetoothWorker> logger)
    {
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Yield immediately so Windows SCM receives SERVICE_RUNNING without blocking on monitor startup
        await Task.Yield();

        _logger.LogInformation("ScamBluetooth Service (Session 0) gestartet.");

        var pipeTask = RunHealthPipeServerAsync(stoppingToken);
        var monitorTask = RunSystemMonitorAsync(stoppingToken);

        await Task.WhenAll(pipeTask, monitorTask);
    }

    private async Task RunSystemMonitorAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                bool driverFound = CheckSysVadDriverPresent();
                bool btagRunning = CheckWindowsServiceRunning("BTAGService");
                bool audioHostRunning = Process.GetProcessesByName("ScamBluetooth.AudioHost").Length > 0;

                string statusMsg = driverFound
                    ? (audioHostRunning ? "Dienst, SysVAD-Treiber und Session-Audio-Host aktiv." : "Dienst und Treiber aktiv; warte auf Benutzersitzung.")
                    : "SysVAD-Treiber (ROOT\\ScamBluetoothAudio) nicht erkannt oder nicht geladen.";

                _latestHealth = new ServiceHealthReport
                {
                    ServiceActive = true,
                    DriverInstalled = driverFound,
                    BluetoothGatewayServiceRunning = btagRunning,
                    AudioHostProcessDetected = audioHostRunning,
                    Message = statusMsg
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Fehler bei Systemstatus-Prüfung.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunHealthPipeServerAsync(CancellationToken ct)
    {
        PipeSecurity? pipeSecurity = null;
        try
        {
            pipeSecurity = new PipeSecurity();
            pipeSecurity.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                PipeAccessRights.ReadWrite,
                AccessControlType.Allow));
            pipeSecurity.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PipeSecurity konnte nicht erstellt werden; nutze Standard-ACL.");
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = pipeSecurity is not null
                    ? NamedPipeServerStreamAcl.Create(
                        IpcConstants.ServicePipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous,
                        4096,
                        4096,
                        pipeSecurity)
                    : new NamedPipeServerStream(
                        IpcConstants.ServicePipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);

                var payload = JsonSerializer.Serialize(_latestHealth, JsonOptions) + "\n";
                var bytes = Encoding.UTF8.GetBytes(payload);
                await server.WriteAsync(bytes, ct);
                await server.FlushAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Service Pipe-Anfrage fehlgeschlagen.");
                try
                {
                    await Task.Delay(250, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private static bool CheckSysVadDriverPresent()
    {
        try
        {
            var pnputilPath = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
            if (!File.Exists(pnputilPath))
            {
                pnputilPath = "pnputil.exe";
            }

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = pnputilPath,
                Arguments = "/enum-devices /class MEDIA /connected",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory
            });
            if (proc is null) return false;
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            return output.Contains("ScamBluetooth", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool CheckWindowsServiceRunning(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }
}
