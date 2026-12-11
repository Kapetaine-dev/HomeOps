using HomeOps.Data;
using HomeOps.Data.Energy;
using HomeOps.Data.Monitoring;
using HomeOps.Worker;
using HomeOps.Worker.Docker;
using HomeOps.Worker.Energy;
using HomeOps.Worker.Heartbeat;
using HomeOps.Worker.Notifications;
using HomeOps.Worker.Probes;
using Microsoft.AspNetCore.DataProtection;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHomeOpsDb();
builder.Services.AddSingleton(TimeProvider.System);
// Configuration invalide : arrêt au démarrage, avec la clé en cause.
var policy = TargetPolicy.From(builder.Configuration);
var smtp = SmtpSettings.From(builder.Configuration);
smtp.EnsureSecretReadable();
builder.Services.AddSingleton(smtp);
builder.Services.AddSingleton(new ConnectorClient(ConnectorSettings.From(builder.Configuration)));
builder.Services.AddSingleton(EnergySettings.From(builder.Configuration));
// Trousseau du Web en lecture seule (ARB-R33) : le worker déchiffre le mot de passe de la prise, sans jamais créer de clé.
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("HomeOps").DisableAutomaticKeyGeneration();
if (builder.Configuration["HomeOps:DataProtectionKeysPath"] is { } keys)
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keys));
builder.Services.AddSingleton<PlugPassword>();
builder.Services.AddSingleton(provider => new ProbeRunner(policy.CheckAsync, provider.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(provider => new ShellyClient(policy.CheckAsync, provider.GetRequiredService<TimeProvider>(),
    provider.GetRequiredService<ILogger<ShellyClient>>()));
builder.Services.AddSingleton<SmtpMailer>();
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<RetentionService>();
builder.Services.AddHostedService<ProbeScheduler>();
builder.Services.AddHostedService<NotificationSender>();
builder.Services.AddHostedService<ContainerChecker>();
builder.Services.AddHostedService<DockerReader>();
builder.Services.AddHostedService<InterventionDispatcher>();
builder.Services.AddHostedService<EnergyCollector>();
builder.Services.AddHostedService<EnergyChecker>();
// Heartbeat externe : sans redirection, l'adresse secrète ne part nulle part ailleurs.
builder.Services.AddSingleton(HeartbeatSettings.From(builder.Configuration));
builder.Services.AddHostedService(provider => new ExternalHeartbeat(provider.GetRequiredService<HeartbeatSettings>(),
    new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }), provider.GetRequiredService<TimeProvider>(),
    provider.GetRequiredService<ILogger<ExternalHeartbeat>>()));

var host = builder.Build();
// Procédures d'exploitation (guide d'exploitation) : même image et mêmes secrets que le worker, seul client du connecteur.
switch (args)
{
    case [Operator.Release, var id]:
        Environment.ExitCode = await Operator.RunAsync(host.Services,
            (db, connector, clock) => Operator.ReleaseAsync(db, connector, clock, id, Console.In, Console.Out));
        return;
    case [Operator.EndRecovery, .. var options] when options is [] or [Operator.Force]:
        Environment.ExitCode = await Operator.RunAsync(host.Services,
            (db, connector, clock) => Operator.EndRecoveryAsync(db, connector, clock, Console.In, Console.Out, force: options is [_]));
        return;
    // Jamais un worker complet sur une saisie incomplète : il reprendrait les commandes pendant une levée de verrou.
    case [_, ..]:
        Console.Error.WriteLine(Operator.Usage);
        Environment.ExitCode = 2;
        return;
}
host.Run();
