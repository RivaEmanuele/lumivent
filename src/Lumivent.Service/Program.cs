using Lumivent.Service;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "Lumivent");
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
