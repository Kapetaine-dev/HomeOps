using HomeOps.Data;
using HomeOps.Data.Monitoring;
using HomeOps.Worker;
using HomeOps.Worker.Probes;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHomeOpsDb();
builder.Services.AddSingleton(TimeProvider.System);
var policy = TargetPolicy.From(builder.Configuration); // configuration invalide : arrêt au démarrage
builder.Services.AddSingleton(provider => new ProbeRunner(policy.CheckAsync, provider.GetRequiredService<TimeProvider>()));
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<RetentionService>();
builder.Services.AddHostedService<ProbeScheduler>();

builder.Build().Run();
