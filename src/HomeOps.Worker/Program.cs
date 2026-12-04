using HomeOps.Data;
using HomeOps.Data.Monitoring;
using HomeOps.Worker;
using HomeOps.Worker.Docker;
using HomeOps.Worker.Notifications;
using HomeOps.Worker.Probes;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHomeOpsDb();
builder.Services.AddSingleton(TimeProvider.System);
// Configuration invalide : arrêt au démarrage, avec la clé en cause.
var policy = TargetPolicy.From(builder.Configuration);
var smtp = SmtpSettings.From(builder.Configuration);
smtp.EnsureSecretReadable();
builder.Services.AddSingleton(smtp);
builder.Services.AddSingleton(new ConnectorClient(ConnectorSettings.From(builder.Configuration)));
builder.Services.AddSingleton(provider => new ProbeRunner(policy.CheckAsync, provider.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<SmtpMailer>();
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<RetentionService>();
builder.Services.AddHostedService<ProbeScheduler>();
builder.Services.AddHostedService<NotificationSender>();
builder.Services.AddHostedService<ContainerChecker>();
builder.Services.AddHostedService<DockerReader>();
builder.Services.AddHostedService<InterventionDispatcher>();

builder.Build().Run();
