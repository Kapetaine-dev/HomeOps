using System.Net;
using HomeOps.Worker.Heartbeat;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HomeOps.Worker.Tests;

/// <summary>§19.1, REC35 : heartbeat externe envoyé seulement si la readiness du Web répond, adresse secrète jamais journalisée.</summary>
public sealed class HeartbeatTests
{
    private static readonly Uri Ready = new("http://web:8080/health/ready");
    private static readonly Uri Observer = new("https://hc-ping.example/7f3a-secret-uuid");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Readiness et observateur simulés : réponse donnée par adresse, appels relevés dans l'ordre.</summary>
    private sealed class Network(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add(request.RequestUri!);
            return Task.FromResult(answer(request.RequestUri!));
        }
    }

    private sealed class Journal : ILogger<ExternalHeartbeat>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e, Func<TState, Exception?, string> format) =>
            Lines.Add($"{level} {format(state, e)} {e}");
    }

    private static (ExternalHeartbeat, Network, Journal) Build(Func<Uri, HttpResponseMessage> answer)
    {
        var network = new Network(answer);
        var journal = new Journal();
        return (new ExternalHeartbeat(new HeartbeatSettings(Observer, Ready), new HttpClient(network), TimeProvider.System, journal), network, journal);
    }

    [Fact]
    public async Task A_ready_instance_signals_the_observer()
    {
        var (heartbeat, network, _) = Build(_ => new HttpResponseMessage(HttpStatusCode.OK));

        Assert.Null(await heartbeat.BeatAsync(Observer, Ct));
        Assert.Equal([Ready, Observer], network.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)] // base, schéma ou worker en défaut
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task An_instance_not_ready_sends_nothing(HttpStatusCode readiness)
    {
        var (heartbeat, network, journal) = Build(_ => new HttpResponseMessage(readiness));

        Assert.Equal($"readiness du Web : HTTP {(int)readiness}", await heartbeat.BeatAsync(Observer, Ct));
        Assert.Equal([Ready], network.Calls);
        await heartbeat.BeatAsync(Observer, Ct);
        Assert.Single(journal.Lines, l => l.StartsWith("Error")); // panne journalisée à son début seulement
    }

    /// <summary>Horloge manuelle : le minuteur ne sonne que sur Tick.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private TimerCallback? callback;
        private object? state;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            (this.callback, this.state) = (callback, state);
            return new Timer();
        }
        public void Tick() => callback!(state);
        private sealed class Timer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => default;
        }
    }

    [Fact]
    public async Task The_first_signal_waits_one_period() // ANO-175 : rien au démarrage, quand le Web n'est pas encore prêt
    {
        var clock = new ManualClock();
        var network = new Network(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var heartbeat = new ExternalHeartbeat(new HeartbeatSettings(Observer, Ready), new HttpClient(network), clock, new Journal());

        await heartbeat.StartAsync(Ct);
        await Task.Delay(200, Ct);
        Assert.Empty(network.Calls);
        clock.Tick();
        for (var i = 0; network.Calls.Count < 2 && i < 500; i++)
            await Task.Delay(10, Ct);
        Assert.Equal([Ready, Observer], network.Calls);
        await heartbeat.StopAsync(Ct);
    }

    [Fact]
    public async Task An_unreachable_web_sends_nothing_and_recovery_is_logged()
    {
        var down = true;
        var (heartbeat, network, journal) = Build(uri => down && uri == Ready
            ? throw new HttpRequestException(HttpRequestError.ConnectionError, "refusé")
            : new HttpResponseMessage(HttpStatusCode.OK));

        Assert.Equal("readiness du Web : ConnectionError", await heartbeat.BeatAsync(Observer, Ct));
        down = false;
        Assert.Null(await heartbeat.BeatAsync(Observer, Ct));
        Assert.Equal([Ready, Ready, Observer], network.Calls);
        Assert.Contains(journal.Lines, l => l.Contains("rétabli"));
    }

    [Fact]
    public async Task An_observer_failure_is_logged_without_its_secret_address()
    {
        var (heartbeat, _, journal) = Build(uri => uri == Ready ? new HttpResponseMessage(HttpStatusCode.OK)
            : throw new HttpRequestException(HttpRequestError.NameResolutionError, $"échec vers {uri}"));

        Assert.Equal("observateur hc-ping.example : NameResolutionError", await heartbeat.BeatAsync(Observer, Ct));
        Assert.DoesNotContain(journal.Lines, l => l.Contains("secret"));
    }

    private static HeartbeatSettings Read(string? content, string environment = "real")
    {
        var file = content is null ? null : Path.GetTempFileName();
        try
        {
            if (file is not null)
                File.WriteAllText(file, content);
            return HeartbeatSettings.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["HomeOps:Environment"] = environment, ["HomeOps:Heartbeat:UrlFile"] = file }).Build());
        }
        finally
        {
            if (file is not null)
                File.Delete(file);
        }
    }

    [Fact]
    public void The_address_is_read_from_its_secret_file()
    {
        Assert.Equal(Observer, Read($"{Observer}\n").Url);
        Assert.Null(Read("").Url); // fichier vide : rien n'est envoyé
        Assert.Null(Read(null).Url);
        Assert.Equal(Ready, Read(null).Readiness);
        Assert.Equal("http", Read("http://target/ping", "lab").Url!.Scheme);
    }

    [Theory]
    [InlineData("http://hc-ping.example/secret")] // en clair hors du lab
    [InlineData("https://user:secret@hc-ping.example/x")]
    [InlineData("hc-ping.example/secret")]
    public void An_unsafe_address_stops_the_startup_without_showing_it(string content)
    {
        var error = Assert.Throws<FormatException>(() => Read(content));

        Assert.DoesNotContain("secret", error.Message);
    }
}
