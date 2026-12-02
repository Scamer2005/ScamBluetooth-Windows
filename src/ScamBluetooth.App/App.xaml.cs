using System.Diagnostics;
using Microsoft.UI.Xaml;
using ScamBluetooth.App.Views;

namespace ScamBluetooth.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnAppUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        EnsureAudioHostRunning();

        try
        {
            _window = new MainWindow();
            _window.Activate();
        }
        catch (Exception ex)
        {
            Program.LogCrash(ex, "App.OnLaunched");
            Program.ShowFatalError(ex);
            Exit();
        }
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Program.LogCrash(e.Exception, "Application.UnhandledException");
    }

    private static void EnsureAudioHostRunning()
    {
        try
        {
            if (Process.GetProcessesByName("ScamBluetooth.AudioHost").Length > 0)
            {
                return;
            }

            var exeDir = AppContext.BaseDirectory;
            var hostExe = Path.Combine(exeDir, "ScamBluetooth.AudioHost.exe");
            if (!File.Exists(hostExe))
            {
                var siblingHostExe = Path.GetFullPath(Path.Combine(exeDir, "..", "Host", "ScamBluetooth.AudioHost.exe"));
                if (File.Exists(siblingHostExe))
                {
                    hostExe = siblingHostExe;
                }
            }

            if (File.Exists(hostExe))
            {
                Process.Start(new ProcessStartInfo(hostExe, "--background")
                {
                    WorkingDirectory = Path.GetDirectoryName(hostExe) ?? exeDir,
                    UseShellExecute = true,
                    CreateNoWindow = true
                });
            }
        }
        catch (Exception ex)
        {
            Program.LogCrash(ex, "EnsureAudioHostRunning");
        }
    }
}
