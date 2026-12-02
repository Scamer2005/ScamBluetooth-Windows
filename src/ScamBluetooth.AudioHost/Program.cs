using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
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

    private static readonly object LogLock = new();

    [STAThread]
    private static async Task Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            LogHostNote($"UNHANDLED DOMAIN EXCEPTION (terminating={e.IsTerminating}):{Environment.NewLine}{e.ExceptionObject}");
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogHostNote($"UNOBSERVED TASK EXCEPTION:{Environment.NewLine}{e.Exception}");
            e.SetObserved();
        };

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
                onOpenUi: () => DispatchBackground(LaunchWinUiApp),
                onStopAudio: () => DispatchBackground(() => coordinator.StopRouting(userInitiated: true)),
                onExitHost: () =>
                {
                    try { cts.Cancel(); } catch { }
                });
            tray.Start();

            await RunIpcServerAsync(coordinator, cts);
        }
        catch (Exception ex)
        {
            LogHostNote($"FATAL ERROR:{Environment.NewLine}{ex}");
            Environment.ExitCode = 1;
        }
    }

    private static void DispatchBackground(Action action)
    {
        _ = Task.Run(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                LogHostNote($"Background action failed: {ex}");
            }
        });
    }

    private static async Task RunIpcServerAsync(AudioRoutingCoordinator coordinator, CancellationTokenSource cts)
    {
        using var ipcGate = new SemaphoreSlim(16, 16);

        while (!cts.Token.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    IpcConstants.AudioHostPipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(cts.Token);

                var acceptedPipe = server;
                server = null; // Ownership transferred to client task

                _ = Task.Run(() => HandlePipeClientAsync(acceptedPipe, coordinator, cts, ipcGate), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                try { server?.Dispose(); } catch { }
                break;
            }
            catch (Exception ex)
            {
                try { server?.Dispose(); } catch { }
                LogHostNote($"IPC accept loop error: {ex.Message}");
                try
                {
                    await Task.Delay(100, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private static async Task HandlePipeClientAsync(
        NamedPipeServerStream server,
        AudioRoutingCoordinator coordinator,
        CancellationTokenSource hostCts,
        SemaphoreSlim ipcGate)
    {
        bool acquired = false;
        try
        {
            using (server)
            {
                try
                {
                    acquired = await ipcGate.WaitAsync(TimeSpan.FromSeconds(5), hostCts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (!acquired)
                {
                    return;
                }

                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(hostCts.Token);
                readCts.CancelAfter(TimeSpan.FromSeconds(5));

                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                var line = await reader.ReadLineAsync(readCts.Token);
                if (string.IsNullOrWhiteSpace(line))
                {
                    return;
                }

                IpcRequest? request;
                try
                {
                    request = JsonSerializer.Deserialize<IpcRequest>(line, JsonOptions);
                }
                catch (JsonException)
                {
                    request = null;
                }

                IpcResponse response;
                if (request is null)
                {
                    response = new IpcResponse { Success = false, ErrorMessage = "Ungültige Anfrage." };
                }
                else if (request.Command == IpcCommandType.ShutdownHost)
                {
                    response = new IpcResponse { Success = true };
                    try { hostCts.Cancel(); } catch { }
                }
                else
                {
                    response = await coordinator.HandleCommandAsync(request);
                }

                var payload = JsonSerializer.Serialize(response, JsonOptions) + "\n";
                var bytes = Encoding.UTF8.GetBytes(payload);

                using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(hostCts.Token);
                writeCts.CancelAfter(TimeSpan.FromSeconds(3));
                await server.WriteAsync(bytes, writeCts.Token);
                await server.FlushAsync(writeCts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Host shutting down or client timed out
        }
        catch (IOException)
        {
            // Client closed pipe early (e.g. client read timeout)
        }
        catch (ObjectDisposedException)
        {
            // Pipe disposed during shutdown
        }
        catch (Exception ex)
        {
            LogHostNote($"IPC client error: {ex}");
        }
        finally
        {
            if (acquired)
            {
                try { ipcGate.Release(); } catch { }
            }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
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
            lock (LogLock)
            {
                File.AppendAllText(
                    Path.Combine(logDir, "audiohost-startup.log"),
                    $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
