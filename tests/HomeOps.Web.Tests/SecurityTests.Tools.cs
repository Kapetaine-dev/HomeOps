using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using HomeOps.Data;
using HomeOps.Data.Energy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HomeOps.Web.Tests;

/// <summary>Outils de la campagne : routes et champs découverts, données hostiles, contenu de la base, journaux.</summary>
public sealed partial class SecurityTests
{
    /// <summary>Contenu hostile des données affichées : sortie d'attribut, balise, SQL.</summary>
    private const string Hostile = "x9'\"><x9-xss onload=alert(1)>'); DROP TABLE service;--";

    /// <summary>Seules routes ouvertes sans session, et seules routes du kiosque ; toutes les autres exigent l'administrateur.</summary>
    private static readonly string[] Anonymous =
    [
        "GET /auth/login", "POST /auth/login", "GET /setup", "POST /setup", "GET /kiosk/activate", "POST /kiosk/activate",
        "GET /health/live", "GET /health/ready",
    ];

    private static readonly string[] Kiosk = ["GET /kiosk", "GET /kiosk/summary", "GET /api/kiosk"];

    private static readonly string[] Invalid =
    [
        "", " ", "a\0b", Hostile, new('a', 60_000), "-1", "0", "2147483647", "2147483648", "99999999999999999999", "1e400", "NaN",
        "2026-02-30", "0001-01-01", "9999-12-31", "a\r\nBcc: pirate@example.org", "../../etc/passwd", "javascript:alert(1)", "‮￿😀",
    ];

    private sealed record Route(string Method, string Pattern, ControllerActionDescriptor? Action)
    {
        public string Key => $"{Method} {Pattern}";
        public bool IsApi => Pattern.StartsWith("/api/");
    }

    /// <summary>Identifiants réels des objets : les refus portent sur des objets existants.</summary>
    private sealed record Ids(Guid Service, Guid Probe, Guid Incident, Guid Intervention)
    {
        public string Url(Route route) => route.Pattern
            .Replace("{serviceId:guid}", Service.ToString())
            .Replace("{id:guid}", (route.IsApi ? Intervention
                : route.Pattern.StartsWith("/probes") ? Probe
                : route.Pattern.StartsWith("/incidents") ? Incident : Service).ToString());
    }

    private static Route[] Routes(TestApp app) =>
    [
        .. app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Select(method =>
                new Route(method, "/" + e.RoutePattern.RawText!.TrimStart('/'), e.Metadata.GetMetadata<ControllerActionDescriptor>()))),
    ];

    /// <summary>Ni contenu hostile brut, ni script, style ou gestionnaire en ligne, que la CSP refuserait.</summary>
    private static void AssertHarmless(Route route, string body)
    {
        Assert.False(body.Contains("<x9-xss") || body.Contains("x9'") || body.Contains("x9\""), $"{route.Key} : contenu hostile non échappé");
        Assert.False(Inline().IsMatch(body), $"{route.Key} : script, style ou gestionnaire en ligne");
    }

    [GeneratedRegex("<script(?![^>]*\\ssrc=)|<style|<[a-z][^<>]*\\s(?:style|on[a-z]+)=\"|href=\"javascript:", RegexOptions.IgnoreCase)]
    private static partial Regex Inline();

    /// <summary>Champs lus par une action : paramètres simples et propriétés des formulaires, avec leur préfixe.</summary>
    private static IEnumerable<string> Names(Route route) => route.Action is null ? [] : route.Action.Parameters
        .Where(p => p.ParameterType != typeof(CancellationToken) && !route.Pattern.Contains($"{{{p.Name}:"))
        .SelectMany(p => IsSimple(p.ParameterType)
            ? [p.Name]
            : p.ParameterType.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(f => f.CanWrite)
                .Select(f => !IsSimple(f.PropertyType) ? throw new InvalidOperationException($"Champ {f.Name} de {route.Key} : type non éprouvé.")
                    : p.BindingInfo?.BinderModelName is { } prefix ? $"{prefix}.{f.Name}" : f.Name));

    /// <summary>Adresse d'un envoi, avec les champs que l'action lit dans l'adresse (filtres des incidents).</summary>
    private static string Url(Route route, Ids ids, Dictionary<string, string> fields)
    {
        var query = route.Action!.Parameters.Where(p => p.BindingInfo?.BindingSource == BindingSource.Query)
            .SelectMany(p => p.ParameterType.GetProperties()).Where(f => fields.ContainsKey(f.Name))
            .Select(f => $"{f.Name}={Uri.EscapeDataString(Cut(fields[f.Name]))}");
        return $"{ids.Url(route)}?{string.Join('&', query)}";

        static string Cut(string value) => value.Length > 5_000 ? value[..5_000] : value;
    }

    private static bool IsSimple(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var t
        && (t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(Guid) || t == typeof(DateOnly) || t == typeof(decimal));

    private static string Head(string value) => value.Length > 40 ? value[..40] + "…" : value;

    /// <summary>Formulaire plausible d'une route, révisions à jour : chaque valeur invalide arrive ainsi le plus loin possible.</summary>
    private static async Task<Dictionary<string, string>> FieldsAsync(TestApp app, Route route, Ids ids)
    {
        await using var db = app.Db();
        var service = await db.Services.AsNoTracking().SingleOrDefaultAsync(s => s.Id == ids.Service, Ct);
        var probe = await db.Probes.AsNoTracking().SingleOrDefaultAsync(p => p.Id == ids.Probe, Ct);
        var settings = await db.InstanceSettings.AsNoTracking().SingleOrDefaultAsync(Ct);
        var link = await db.DockerAssociations.AsNoTracking().SingleOrDefaultAsync(a => a.ServiceId == ids.Service && a.InactiveAt == null, Ct);
        var energy = (await db.LatestAsync(Ct)).Revision();
        return Names(route).ToDictionary(n => n, n => (route.Pattern, n) switch
        {
            ("/settings", "Version") => settings!.Version.ToString(),
            ("/auth/login", "Password") => TestApp.Password,
            ("/setup", "Password" or "Confirmation") => TestApp.Password,
            ("/setup", "Secret") => TestApp.BootstrapSecret,
            ("/setup", "Login") => "a\tb", // refusé : l'instance reste vierge
            ("/probes/{id:guid}/retire", "revision") => "-1", // périmée : la sonde reste en service
            (_, "Login") => TestApp.Login,
            (_, "ReturnUrl" or "returnUrl") => "/services",
            (_, "CurrentPassword") => TestApp.Password,
            (_, "NewPassword" or "Confirmation") => "un autre mot de passe solide",
            (_, "KioskSecret") => "faux",
            (_, "Name") => "Nom",
            (_, "Address") => "https://nas.lan",
            (_, "Description" or "Notes" or "text" or "reason") => "Texte",
            (_, "Version" or "version") => service!.Version.ToString(),
            (_, "confirmationName") => "autre nom",
            (_, "Type") => "Http",
            (_, "Target") => "https://192.0.2.60/",
            (_, "Port") => "443",
            (_, "Sni") => "nas.lan",
            (_, "IntervalSeconds" or "DefaultIntervalSeconds") => "60",
            (_, "TimeoutSeconds" or "DefaultTimeoutSeconds") => "5",
            (_, "ExpectedStatus") => "200",
            (_, "FailThreshold" or "DefaultFailThreshold" or "SuccessThreshold" or "DefaultSuccessThreshold") => "3",
            (_, "Revision") => probe!.Revision.ToString(),
            (_, "ConfirmReplacement" or "confirmed" or "ReduceMotion") => "true",
            (_, "key") => Guid.NewGuid().ToString(),
            (_, "containerId") => new('b', 64),
            (_, "associationRevision") => link!.Revision.ToString(),
            (_, "action") => "Stop",
            (_, "protection" or "mode") => "Maintenance",
            (_, "durationMinutes") => "60",
            (_, "modeRevision") => service!.ModeRevision.ToString(),
            (_, "NotificationEmail") => "admin@example.org",
            (_, "Timezone") => "Europe/Paris",
            (_, "TlsWarningDays") => "14",
            (_, "theme") => "Dark",
            (_, "Energy.Enabled" or "Energy.RemovePassword") => "false", // sans test : la route energy/test l'éprouve
            (_, "Energy.Address") => "192.0.2.50",
            (_, "Energy.Password") => "prise",
            (_, "Energy.Tariff") => "0,25",
            (_, "Energy.MaxPowerW") => "3680",
            (_, "Energy.Revision") => energy.ToString(),
            (_, "Status" or "Service" or "From" or "To" or "Page") => "", // filtres des incidents, dans l'adresse
            _ => throw new InvalidOperationException($"Champ « {n} » de {route.Key} sans valeur d'essai : à ajouter."),
        });
    }

    /// <summary>Remet ce qu'un envoi accepté a pu changer (verrouillage, sondes et services ajoutés, commande, mode) ; worker vivant.</summary>
    private static async Task ResetAsync(TestApp app, Ids ids)
    {
        await using var db = app.Db();
        await db.AdminAccounts.ExecuteUpdateAsync(u => u.SetProperty(a => a.FailedLoginCount, 0).SetProperty(a => a.LockoutUntil, (DateTimeOffset?)null), Ct);
        await db.Probes.Where(p => p.Id != ids.Probe).ExecuteDeleteAsync(Ct);
        await db.Services.Where(s => s.Id != ids.Service).ExecuteDeleteAsync(Ct);
        await db.Maintenances.ExecuteDeleteAsync(Ct);
        await db.Interventions.Where(i => i.Id != ids.Intervention).ExecuteDeleteAsync(Ct);
        await db.TryBeatAsync(DateTimeOffset.UtcNow, TimeSpan.Zero, Ct);
        await db.Services.ExecuteUpdateAsync(u => u.SetProperty(s => s.Mode, ServiceMode.Normal), Ct);
    }

    /// <summary>Toutes les lignes de toutes les tables, pour prouver qu'une requête n'a rien changé.</summary>
    private static async Task<string> DumpAsync(TestApp app)
    {
        await using var db = app.Db();
        var tables = await db.Database.SqlQueryRaw<string>("SELECT tablename::text AS value FROM pg_tables WHERE schemaname = 'public'").ToListAsync(Ct);
        Assert.Contains("audit_event", tables);
        List<string> rows = [];
#pragma warning disable EF1002 // noms de tables lus dans le catalogue
        foreach (var table in tables)
            rows.AddRange(await db.Database.SqlQueryRaw<string>($"SELECT '{table} ' || t::text AS value FROM {table} t").ToListAsync(Ct));
#pragma warning restore EF1002
        return string.Join('\n', rows.Order(StringComparer.Ordinal));
    }

    /// <summary>Instance connectée (administrateur et kiosque) dont chaque texte affiché, saisi ou reçu, est hostile.</summary>
    private static async Task<(HttpClient Admin, HttpClient Kiosk, Ids Ids)> SeedAsync(TestApp app)
    {
        var admin = app.Browser();
        var kiosk = app.Browser();
        await app.InitializeAsync(admin);
        await TestApp.LoginAsync(admin);
        await kiosk.PostFormAsync("/kiosk/activate", new() { ["KioskSecret"] = TestApp.KioskSecret });

        var now = DateTimeOffset.UtcNow;
        var ids = new Ids(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (link, source) = (Guid.NewGuid(), Guid.NewGuid());
        await using var db = app.Db();
        db.Services.Add(new Service
        {
            Id = ids.Service, Name = Hostile, NormalizedName = Hostile.ToUpperInvariant(), Address = "https://nas.lan/?" + Hostile,
            Description = Hostile, TroubleshootingNotes = Hostile, Mode = ServiceMode.Maintenance,
        });
        db.Probes.Add(new Probe
        {
            Id = ids.Probe, ServiceId = ids.Service, Name = Hostile, Type = ProbeType.Http, Target = "https://192.0.2.60/?" + Hostile,
            IntervalSeconds = 60, TimeoutSeconds = 5, ExpectedStatus = 200, FailThreshold = 3, SuccessThreshold = 2, Revision = 1,
        });
        await db.SaveChangesAsync(Ct);
        db.ProbeStates.Add(new ProbeState { ProbeId = ids.Probe });
        db.Maintenances.Add(new Maintenance { Id = Guid.NewGuid(), ServiceId = ids.Service, StartedAt = now, EndsAt = now.AddHours(1), Reason = Hostile });
        db.ProbeResults.Add(new ProbeResult
        {
            Id = Guid.NewGuid(), ExecutionId = Guid.NewGuid(), ProbeId = ids.Probe, ProbeRevision = 1, StartedAt = now.AddMinutes(-1),
            ObservedAt = now.AddMinutes(-1), DurationMs = 10, Outcome = ProbeOutcome.Fail, ErrorCode = Hostile,
        });
        db.Incidents.Add(new Incident
        {
            Id = ids.Incident, ProbeId = ids.Probe, ProbeRevision = 1, TargetSnapshot = Hostile, TypeSnapshot = ProbeType.Http,
            Status = IncidentStatus.Open, FirstFailureAt = now.AddMinutes(-3), OpenedAt = now.AddMinutes(-1),
        });
        db.DockerAssociations.Add(new DockerAssociation
        {
            Id = link, ServiceId = ids.Service, ConnectorId = Hostile, ContainerId = new('a', 64), Revision = 1, ActiveFrom = now.AddHours(-1),
            LastState = DockerState.Running, LastObservedAt = now,
        });
        db.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(), EventKey = "test:essai", Recipient = "admin@example.org", Type = NotificationType.Test,
            State = NotificationState.Failed, Attempts = 1, LastError = Hostile, CreatedAt = now.AddHours(-1),
        });
        db.EnergySources.Add(new EnergySource
        {
            Id = source, DeviceIdentity = Hostile, Kind = EnergySourceKind.Real, Enabled = true, Address = "192.0.2.50",
            ConfiguredAt = now.AddDays(-1), TariffEurPerKwh = 0.25m, MaxPowerW = 3680,
        });
        await db.SaveChangesAsync(Ct);
        db.IncidentNotes.Add(new IncidentNote { Id = Guid.NewGuid(), IncidentId = ids.Incident, CreatedAt = now, Text = Hostile });
        db.Interventions.Add(new Intervention
        {
            Id = ids.Intervention, AssociationId = link, ConnectorId = Hostile, ContainerId = new('a', 64), IdempotencyKey = Guid.NewGuid(),
            RequestHash = new byte[32], Action = InterventionAction.Start, State = InterventionState.Failed, RequestedAt = now,
            DispatchedAt = now, CompletedAt = now, ResultCode = Hostile,
        });
        db.EnergyReadings.Add(new EnergyReading
        {
            Id = Guid.NewGuid(), SourceId = source, ObservedAt = now.AddMinutes(-1), Quality = ReadingQuality.Error, ErrorCode = Hostile,
        });
        await db.SaveChangesAsync(Ct);
        return (admin, kiosk, ids);
    }

    /// <summary>Journaux tels qu'écrits par l'application, avec leurs exceptions et leurs portées (référence de la requête).</summary>
    private sealed class CapturedLogs : ILoggerProvider, ILogger, ISupportExternalScope
    {
        private IExternalScopeProvider scopes = new LoggerExternalScopeProvider();
        public ConcurrentQueue<string> Lines { get; } = new();

        public void Attach(IWebHostBuilder builder) => builder.ConfigureLogging(l => l.AddProvider(this));
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => scopes = scopeProvider;
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => scopes.Push(state);
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var line = new System.Text.StringBuilder();
            scopes.ForEachScope((scope, l) => l.Append(scope).Append(" => "), line);
            Lines.Enqueue($"{line}{formatter(state, exception)} {exception}");
        }
        public void Dispose() { }
    }
}
