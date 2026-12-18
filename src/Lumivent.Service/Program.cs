using Lumivent.Service;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "Lumivent");
builder.Services.AddSingleton<ServiceState>();
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<LightingHostedService>();
builder.Services.AddHostedService<IpcHostedService>();

var host = builder.Build();
host.Run();
