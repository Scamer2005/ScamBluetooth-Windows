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
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        EnsureAudioHostRunning();
        _window = new MainWindow();
        _window.Activate();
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
            if (File.Exists(hostExe))
            {
                Process.Start(new ProcessStartInfo(hostExe, "--background")
                {
                    UseShellExecute = true,
                    CreateNoWindow = true
                });
            }
        }
        catch
        {
            // UI still launches and reports AudioHost connection state transparently
        }
    }
}
