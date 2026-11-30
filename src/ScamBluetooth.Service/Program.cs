using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ScamBluetooth.Service;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "ScamBluetoothService";
});
builder.Services.AddHostedService<ScamBluetoothWorker>();

var host = builder.Build();
host.Run();
