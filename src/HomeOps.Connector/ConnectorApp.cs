using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Data.Sqlite;

namespace HomeOps.Connector;

/// <summary>Demande d'opération du worker (spec §14.4) ; l'empreinte couvre la demande côté HomeOps (§14.3).</summary>
public sealed record OperationRequest(Guid OperationId, string? ContainerId, string? Action, string? RequestHash);

public sealed record ContainerView(string State, string? Health, DateTime ObservedAt);

/// <summary>
/// Connecteur Docker (spec §4.2, §10.2, §14.4) : API privée en mTLS sur le port de l'API, santé en clair sur le port
/// d'exploitation. Seuls les conteneurs de la liste, sans étiquette HomeOps, sont lus ou pilotés.
/// </summary>
public static class ConnectorApp
{
    static readonly string[] Actions = ["start", "stop", "restart"];
    /// <summary>Part de l'échéance réservée aux deux inspections qui encadrent un arrêt.</summary>
    const int InspectMarginSeconds = 5;

    public static WebApplication Create(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var options = ConnectorOptions.Load(builder.Configuration);
        builder.Services.AddSingleton(options).AddSingleton<DockerEngine>().AddSingleton<Journal>()
            .AddProblemDetails(o => o.CustomizeProblemDetails = c =>
            {
                if (c.Exception is not null)
                    c.ProblemDetails.Extensions["code"] = c.Exception is SqliteException ? "JOURNAL_UNAVAILABLE" : "INTERNAL_ERROR";
            });
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 4096;
            kestrel.ConfigureHttpsDefaults(https =>
            {
                https.SslProtocols = SslProtocols.Tls13;
                https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
                https.ClientCertificateValidation = (certificate, _, _) => options.Accepts(certificate);
                // Certificat épinglé : aucune révocation ni téléchargement d'AIA, pour ne jamais contacter une adresse
                // choisie par un client inconnu (même leçon qu'ANO-016).
                https.CheckCertificateRevocation = false;
                https.OnAuthenticate = (_, ssl) => ssl.CertificateChainPolicy = ChainPolicy();
            });
        });

        var app = builder.Build();
        app.Services.GetRequiredService<Journal>().Initialize();
        // Erreur imprévue : Problem Details sans détail ; journal illisible avant toute exécution : 503 (spec §14.3).
        app.UseExceptionHandler(new ExceptionHandlerOptions { StatusCodeSelector = e => e is SqliteException ? 503 : 500 });
        // L'API seulement en mTLS, la santé seulement en clair : le port réel décide, jamais l'en-tête Host.
        app.Use((context, next) =>
        {
            var api = context.Request.Path.StartsWithSegments("/v1");
            if (api ? context.Request.IsHttps && context.Connection.ClientCertificate is not null : !context.Request.IsHttps)
                return next(context);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        });
        app.MapGet("/health/ready", Ready);
        app.MapGet("/v1/containers/{id}/state", State);
        app.MapPost("/v1/operations", Submit);
        // Absente : avec la date de création du journal, seule preuve qu'une demande antérieure n'a pas été reçue.
        app.MapGet("/v1/operations/{id:guid}", (Guid id, Journal journal) =>
            journal.Find(id) is { } operation ? Results.Ok(operation) : Results.Problem(statusCode: 404,
                extensions: new Dictionary<string, object?> { ["code"] = "OPERATION_NOT_FOUND", ["journalSince"] = journal.Since() }));
        return app;
    }

    internal static X509ChainPolicy ChainPolicy() => new() { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck };

    /// <summary>Moteur servant l'API figée et journal accessible en écriture.</summary>
    static async Task<IResult> Ready(DockerEngine docker, Journal journal, ILoggerFactory logs)
    {
        var log = logs.CreateLogger(typeof(ConnectorApp));
        try
        {
            if (await docker.VersionAsync() is not { } engine)
            {
                log.LogWarning("Moteur Docker sans l'API {Version} : connecteur indisponible.", DockerEngine.ApiVersion);
                return Results.StatusCode(503);
            }
            journal.Check();
            return Results.Ok(new { engine, api = DockerEngine.ApiVersion });
        }
        catch (Exception e)
        {
            log.LogWarning("Connecteur indisponible : {Error}", e.GetType().Name);
            return Results.StatusCode(503);
        }
    }

    static async Task<IResult> State(string id, ConnectorOptions options, DockerEngine docker)
    {
        if (!options.Allowlist.Contains(id))
            return Problem(403, "CONTAINER_NOT_ALLOWED");
        using var deadline = new CancellationTokenSource(options.ActionTimeout);
        var (container, problem) = await InspectAllowed(id, docker, deadline.Token);
        return problem ?? Results.Ok(new ContainerView(container!.State, container.Health, DateTime.UtcNow));
    }

    /// <summary>
    /// Opération journalisée avant Docker puis exécutée jusqu'au bout, même si le worker a raccroché : une répétition
    /// relit le journal, une même opération n'appelle jamais Docker deux fois (REQ-D08, REQ-D09). Une seule échéance
    /// couvre les appels à Docker, sous le délai de 30 s du worker.
    /// </summary>
    static async Task<IResult> Submit(OperationRequest request, ConnectorOptions options, DockerEngine docker, Journal journal,
        ILoggerFactory logs)
    {
        if (request.ContainerId is not { } id || !ConnectorOptions.FullId().IsMatch(id) || !Actions.Contains(request.Action)
            || request.RequestHash is not { } hash || !ConnectorOptions.FullId().IsMatch(hash) || request.OperationId == Guid.Empty)
            return Problem(400, "REQUEST_INVALID");
        if (journal.Find(request.OperationId) is { } known)
            return Replay(known, request);
        if (!options.Allowlist.Contains(id))
            return Problem(403, "CONTAINER_NOT_ALLOWED");
        using var deadline = new CancellationTokenSource(options.ActionTimeout);
        var (container, problem) = await InspectAllowed(id, docker, deadline.Token);
        if (problem is not null)
            return problem;
        // Le délai d'arrêt propre du conteneur est respecté : s'il ne tient pas dans l'échéance, refus avant toute commande.
        if (request.Action != "start" && container!.StopTimeout + InspectMarginSeconds > options.ActionTimeout.TotalSeconds)
            return Problem(422, "STOP_TIMEOUT_TOO_LONG");

        var operation = new Operation(request.OperationId, id, request.Action!, hash, "RUNNING", null, null, DateTime.UtcNow, null);
        switch (journal.TryStart(operation))
        {
            case StartResult.Duplicate:
                return Replay(journal.Find(request.OperationId)!, request);
            case StartResult.Busy:
                return Problem(409, "CONTAINER_BUSY");
        }
        var (state, code, containerState) = await Execute(docker, id, operation.Action, deadline.Token);
        var log = logs.CreateLogger(typeof(ConnectorApp));
        Operation done;
        try
        {
            done = journal.Finish(operation.OperationId, state, code, containerState);
        }
        catch (SqliteException e)
        {
            // L'opération reste RUNNING, puis devient UNKNOWN passé son budget : jamais rejouée.
            log.LogError("Opération {OperationId} : résultat {State} non journalisé ({Error}).", operation.OperationId, state, e.SqliteErrorCode);
            return Problem(500, "JOURNAL_UNAVAILABLE");
        }
        log.LogInformation("Opération {OperationId} : {Action} {Container} → {State} {Code}",
            done.OperationId, done.Action, id[..12], done.State, done.Code);
        return Results.Ok(done);
    }

    /// <summary>Résultat de Docker vérifié par l'état attendu ; tout doute après l'envoi donne UNKNOWN (spec §10.2).</summary>
    static async Task<(string State, string? Code, string? ContainerState)> Execute(DockerEngine docker, string id, string action,
        CancellationToken deadline)
    {
        HttpStatusCode status;
        try
        {
            status = await docker.RunAsync(id, action, deadline);
        }
        catch (Exception e) when (DockerEngine.NotSent(e))
        {
            return ("FAILED", "DOCKER_UNREACHABLE", null);
        }
        catch (Exception)
        {
            return ("UNKNOWN", "DOCKER_NO_RESPONSE", null);
        }
        if (status == HttpStatusCode.NotFound)
            return ("FAILED", "CONTAINER_NOT_FOUND", null);
        if (status is not (HttpStatusCode.NoContent or HttpStatusCode.NotModified))
            return ("FAILED", "DOCKER_ERROR", null);
        ContainerInfo? after;
        try
        {
            after = await docker.InspectAsync(id, deadline);
        }
        catch (Exception)
        {
            return ("UNKNOWN", "STATE_UNVERIFIED", null);
        }
        if (after is null)
            return ("FAILED", "CONTAINER_NOT_FOUND", null);
        var expected = action == "stop" ? after.State is not ("running" or "restarting") : after.State == "running";
        return expected ? ("SUCCEEDED", null, after.State) : ("FAILED", "UNEXPECTED_STATE", after.State);
    }

    static IResult Replay(Operation known, OperationRequest request) =>
        known.ContainerId != request.ContainerId || known.Action != request.Action || known.RequestHash != request.RequestHash
            ? Problem(409, "IDEMPOTENCY_CONFLICT")
            : known.State == "RUNNING" ? Results.Accepted(value: known) : Results.Ok(known);

    /// <summary>Inspection préalable : tout échec de lecture de Docker, avant journalisation, vaut 503 (spec §14.3).</summary>
    static async Task<(ContainerInfo? Container, IResult? Problem)> InspectAllowed(string id, DockerEngine docker,
        CancellationToken deadline)
    {
        ContainerInfo? container;
        try
        {
            container = await docker.InspectAsync(id, deadline);
        }
        catch (Exception)
        {
            return (null, Problem(503, "DOCKER_UNAVAILABLE"));
        }
        return container switch
        {
            null => (null, Problem(404, "CONTAINER_NOT_FOUND")),
            { Protected: true } => (null, Problem(403, "CONTAINER_PROTECTED")),
            _ => (container, null),
        };
    }

    static IResult Problem(int status, string code) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });
}
