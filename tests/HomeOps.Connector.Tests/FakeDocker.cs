using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace HomeOps.Connector.Tests;

/// <summary>Conteneur du faux moteur ; ses variables d'environnement ne doivent jamais sortir du connecteur.</summary>
sealed class FakeContainer
{
    public string Id { get; } = RandomNumberGenerator.GetHexString(64, lowercase: true);
    public string State { get; set; } = "running";
    public string? Health { get; set; }
    public int? StopTimeout { get; set; }
    public Dictionary<string, string> Labels { get; } = [];
}

/// <summary>
/// Faux Docker Engine sur un socket Unix : inspect, start, stop, restart et version, comme le moteur réel. Respond remplace
/// le comportement d'une commande (statut, délai) ; Actions trace chaque commande reçue, avec ses paramètres ;
/// InspectDelay ralentit l'inspection.
/// </summary>
sealed class FakeDocker : IAsyncDisposable
{
    static readonly JsonSerializerOptions Docker = new(); // propriétés en PascalCase, comme l'API Docker
    readonly WebApplication app;

    public string Socket { get; }
    public ConcurrentDictionary<string, FakeContainer> Containers { get; } = new();
    public ConcurrentQueue<string> Actions { get; } = new();
    public Func<FakeContainer, string, Task<int>>? Respond { get; set; }
    public string MinApiVersion { get; set; } = "1.24";
    public TimeSpan InspectDelay { get; set; }

    FakeDocker(string socket, WebApplication app) => (Socket, this.app) = (socket, app);

    public FakeContainer Add(Action<FakeContainer>? configure = null)
    {
        var container = new FakeContainer();
        configure?.Invoke(container);
        Containers[container.Id] = container;
        return container;
    }

    public static async Task<FakeDocker> StartAsync()
    {
        var socket = Path.Combine(Path.GetTempPath(), $"hod-{Guid.NewGuid():N}"[..12] + ".sock");
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k => k.ListenUnixSocket(socket));
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var docker = new FakeDocker(socket, app);
        app.MapGet("/version", () => Results.Json(new { Version = "29.0.0", ApiVersion = "1.52", MinAPIVersion = docker.MinApiVersion }, Docker));
        app.MapGet("/v1.44/containers/{id}/json", async (string id) =>
        {
            await Task.Delay(docker.InspectDelay);
            return docker.Containers.TryGetValue(id, out var c)
                ? Results.Json(new
                {
                    c.Id,
                    State = new { Status = c.State, Health = c.Health is null ? null : new { Status = c.Health } },
                    Config = new { Env = new[] { "DB_PASSWORD=hunter2" }, c.Labels, c.StopTimeout },
                }, Docker)
                : Results.NotFound();
        });
        app.MapPost("/v1.44/containers/{id}/{action}", async (string id, string action, HttpRequest request) =>
        {
            docker.Actions.Enqueue($"{action} {id}{request.QueryString}");
            if (!docker.Containers.TryGetValue(id, out var c))
                return Results.NotFound();
            if (docker.Respond is { } respond)
                return Results.StatusCode(await respond(c, action));
            var already = (action == "start" && c.State == "running") || (action == "stop" && c.State != "running");
            c.State = action == "stop" ? "exited" : "running";
            return Results.StatusCode(already ? 304 : 204);
        });
        await app.StartAsync();
        return docker;
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        File.Delete(Socket);
    }
}
