using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace ScamBluetooth.App;

public static class Program
{
    private const string MainWindowTitle = "ScamBluetooth — Audio Bridge & Bluetooth Redirector";

    [DllImport("Microsoft.ui.xaml.dll")]
    private static extern void XamlCheckProcessRequirements();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    [STAThread]
    private static void Main(string[] args)
    {
        try
        {
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);

            var existingHwnd = FindWindowW(null, MainWindowTitle);
            if (existingHwnd != IntPtr.Zero && IsWindowVisible(existingHwnd))
            {
                ShowWindow(existingHwnd, 9); // SW_RESTORE
                SetForegroundWindow(existingHwnd);
                return;
            }

            RegisterGlobalExceptionHandlers();

            XamlCheckProcessRequirements();
            WinRT.ComWrappersSupport.InitializeComWrappers();

            Application.Start(_ =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                try
                {
                    _ = new App();
                }
                catch (Exception ex)
                {
                    LogCrash(ex, "App.Constructor");
                    ShowFatalError(ex);
                    throw;
                }
            });
        }
        catch (Exception ex)
        {
            LogCrash(ex, "Program.Main");
            ShowFatalError(ex);
            Environment.ExitCode = 1;
        }
    }

    private static void RegisterGlobalExceptionHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                LogCrash(ex, "AppDomain.UnhandledException");
            }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogCrash(e.Exception, "TaskScheduler.UnobservedTaskException");
            e.SetObserved();
        };
    }

    internal static void LogCrash(Exception ex, string source)
    {
        try
        {
            var logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScamBluetooth",
                "Logs");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(
                Path.Combine(logDir, "app-startup.log"),
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] [{source}]{Environment.NewLine}{ex}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}");
        }
        catch
        {
            // Ignore logging failures
        }
    }

    internal static void ShowFatalError(Exception ex)
    {
        try
        {
            var logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScamBluetooth",
                "Logs",
                "app-startup.log");

            MessageBoxW(
                IntPtr.Zero,
                $"Die ScamBluetooth-Oberfläche konnte nicht gestartet werden.\n\nFehler: {ex.Message}\n\nDetails wurden gespeichert unter:\n{logPath}",
                "ScamBluetooth — Startfehler",
                0x00000010 /* MB_ICONERROR */);
        }
        catch
        {
            // Ignore MessageBox failures
        }
    }
}
