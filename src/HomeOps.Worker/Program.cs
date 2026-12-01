using HomeOps.Data;
using HomeOps.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHomeOpsDb();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHostedService<Worker>();

builder.Build().Run();
