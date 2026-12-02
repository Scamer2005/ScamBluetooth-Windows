using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using ScamBluetooth.AudioHost.Routing;
using ScamBluetooth.AudioHost.Tray;
using ScamBluetooth.Core.Ipc;
using ScamBluetooth.Core.Settings;

namespace ScamBluetooth.AudioHost;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [STAThread]
    private static async Task Main(string[] args)
    {
        try
        {
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);

            using var singleInstance = new Mutex(true, @"Local\ScamBluetooth.AudioHost.Singleton", out bool createdNew);
            if (!createdNew)
            {
                return;
            }

            using var cts = new CancellationTokenSource();
            var settingsStore = new SettingsStore();
            using var coordinator = new AudioRoutingCoordinator(settingsStore);
            await coordinator.InitializeAsync();

            using var tray = new TrayIconController(
                onOpenUi: LaunchWinUiApp,
                onStopAudio: () => coordinator.StopRouting(userInitiated: true),
                onExitHost: () => cts.Cancel());
            tray.Start();

            await RunIpcServerAsync(coordinator, cts);
        }
        catch (Exception ex)
        {
            try
            {
                var logDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ScamBluetooth",
                    "Logs");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(
                    Path.Combine(logDir, "audiohost-startup.log"),
                    $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] ERROR:{Environment.NewLine}{ex}{Environment.NewLine}");
            }
            catch { }
            Environment.ExitCode = 1;
        }
    }

    private static async Task RunIpcServerAsync(AudioRoutingCoordinator coordinator, CancellationTokenSource cts)
    {
        while (!cts.Token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    IpcConstants.AudioHostPipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(cts.Token);

                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                var line = await reader.ReadLineAsync(cts.Token);
                if (string.IsNullOrWhiteSpace(line)) continue;

                var request = JsonSerializer.Deserialize<IpcRequest>(line, JsonOptions);
                IpcResponse response;

                if (request is null)
                {
                    response = new IpcResponse { Success = false, ErrorMessage = "Ungültige Anfrage." };
                }
                else if (request.Command == IpcCommandType.ShutdownHost)
                {
                    response = new IpcResponse { Success = true };
                    cts.Cancel();
                }
                else
                {
                    response = await coordinator.HandleCommandAsync(request);
                }

                var payload = JsonSerializer.Serialize(response, JsonOptions) + "\n";
                var bytes = Encoding.UTF8.GetBytes(payload);
                await server.WriteAsync(bytes, cts.Token);
                await server.FlushAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(100);
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static void LaunchWinUiApp()
    {
        try
        {
            var existingHwnd = FindWindowW(null, "ScamBluetooth — Audio Bridge & Bluetooth Redirector");
            if (existingHwnd != IntPtr.Zero && IsWindowVisible(existingHwnd))
            {
                ShowWindow(existingHwnd, 9); // SW_RESTORE
                SetForegroundWindow(existingHwnd);
                return;
            }

            var hostDir = AppContext.BaseDirectory;
            var uiExe = Path.Combine(hostDir, "ScamBluetooth.App.exe");
            if (!File.Exists(uiExe))
            {
                var siblingUiExe = Path.GetFullPath(Path.Combine(hostDir, "..", "App", "ScamBluetooth.App.exe"));
                if (File.Exists(siblingUiExe))
                {
                    uiExe = siblingUiExe;
                }
            }

            if (File.Exists(uiExe))
            {
                Process.Start(new ProcessStartInfo(uiExe)
                {
                    WorkingDirectory = Path.GetDirectoryName(uiExe) ?? hostDir,
                    UseShellExecute = true
                });
            }
            else
            {
                LogHostNote($"UI executable not found at '{uiExe}'.");
            }
        }
        catch (Exception ex)
        {
            LogHostNote($"LaunchWinUiApp failed: {ex}");
        }
    }

    private static void LogHostNote(string message)
    {
        try
        {
            var logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScamBluetooth",
                "Logs");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(
                Path.Combine(logDir, "audiohost-startup.log"),
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch { }
    }
}
