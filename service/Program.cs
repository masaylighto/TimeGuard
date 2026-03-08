using TimeGuard.Common;
using TimeGuard.Service;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options => options.ServiceName = "TimeGuard");
builder.Services.AddSingleton(new TimeGuardDataStore());
builder.Services.AddHostedService<TimeGuardWorker>();

var host = builder.Build();
host.Run();
