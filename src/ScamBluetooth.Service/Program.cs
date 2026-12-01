using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ScamBluetooth.Service;

const string ServiceNameConst = "ScamBluetoothService";

static void WriteStartupLog(string message, bool isError = false)
{
    var formatted = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] {(isError ? "ERROR" : "INFO")} {message}{Environment.NewLine}";

    try
    {
        var baseLogDir = Path.Combine(AppContext.BaseDirectory, "Logs");
        Directory.CreateDirectory(baseLogDir);
        File.AppendAllText(Path.Combine(baseLogDir, "service-startup.log"), formatted);
    }
    catch
    {
        // Fallback to ProgramData if Program Files is temporarily read-only
        try
        {
            var programDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "ScamBluetooth",
                "Logs");
            Directory.CreateDirectory(programDataDir);
            File.AppendAllText(Path.Combine(programDataDir, "service-startup.log"), formatted);
        }
        catch
        {
            // Ignore secondary log write failures
        }
    }

    if (isError && OperatingSystem.IsWindows())
    {
        try
        {
            if (!EventLog.SourceExists(ServiceNameConst))
            {
                EventLog.CreateEventSource(ServiceNameConst, "Application");
            }
            EventLog.WriteEntry(ServiceNameConst, message, EventLogEntryType.Error);
        }
        catch
        {
            try
            {
                EventLog.WriteEntry("Application", $"[{ServiceNameConst}] {message}", EventLogEntryType.Error);
            }
            catch
            {
                // Ignore EventLog permission failures
            }
        }
    }
}

try
{
    // Windows services default to C:\Windows\System32; switch explicitly to executable directory
    Directory.SetCurrentDirectory(AppContext.BaseDirectory);
    WriteStartupLog($"Starte {ServiceNameConst}. BaseDirectory={AppContext.BaseDirectory}, Interactive={Environment.UserInteractive}");

    var settings = new HostApplicationBuilderSettings
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    };

    var builder = Host.CreateApplicationBuilder(settings);

    builder.Services.AddWindowsService(options =>
    {
        options.ServiceName = ServiceNameConst;
    });

    builder.Services.Configure<HostOptions>(options =>
    {
        options.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore;
        options.ShutdownTimeout = TimeSpan.FromSeconds(10);
    });

    builder.Services.AddHostedService<ScamBluetoothWorker>();

    var host = builder.Build();
    WriteStartupLog("Host erstellt. Übergebe Steuerung an SCM / Run().");
    host.Run();
    WriteStartupLog("Host regulär beendet.");
}
catch (Exception ex)
{
    WriteStartupLog($"Kritischer Startfehler in {ServiceNameConst}:{Environment.NewLine}{ex}", isError: true);
    Environment.ExitCode = 1;
    throw;
}
