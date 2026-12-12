using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using HomeOps.Data;
using HomeOps.Data.Monitoring;
using HomeOps.Worker.Probes;

namespace HomeOps.Worker.Tests;

/// <summary>REC08 : résultats typés des sondes HTTP, TCP et TLS face à de vrais serveurs locaux.</summary>
public sealed class ProbeRunnerTests
{
    private static readonly ProbeRunner Runner = new(LocalServer.Loopback, TimeProvider.System);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("200 OK", ProbeOutcome.Pass, null, (short)200)]
    [InlineData("500 Internal Server Error", ProbeOutcome.Fail, ProbeErrors.HttpStatus, (short)500)]
    public async Task Http_compares_the_exact_status(string statusLine, ProbeOutcome outcome, string? code, short status)
    {
        await using var server = new LocalServer(LocalServer.Http(statusLine));

        var observation = await Runner.RunAsync(LocalServer.Probe(ProbeType.Http, $"http://localhost:{server.Port}/sante"), Ct);

        Assert.Equal(new Observation(outcome, code, status), observation);
    }

    [Fact]
    public async Task Http_does_not_follow_a_redirect()
    {
        await using var elsewhere = new LocalServer(LocalServer.Http("200 OK"));
        await using var server = new LocalServer(LocalServer.Http("302 Found", $"Location: http://localhost:{elsewhere.Port}/\r\n"));

        var observation = await Runner.RunAsync(LocalServer.Probe(ProbeType.Http, $"http://localhost:{server.Port}/"), Ct);

        Assert.Equal(new Observation(ProbeOutcome.Fail, ProbeErrors.HttpStatus, 302), observation);
        Assert.Equal(0, elsewhere.Connections);
    }

    [Fact]
    public async Task Https_refuses_an_untrusted_certificate()
    {
        using var certificate = LocalServer.Certificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        await using var server = new LocalServer(LocalServer.Http("200 OK"), certificate);

        var observation = await Runner.RunAsync(LocalServer.Probe(ProbeType.Http, $"https://localhost:{server.Port}/"), Ct);

        Assert.Equal(new Observation(ProbeOutcome.Fail, ProbeErrors.TlsUntrusted), observation);
    }

    [Fact]
    public async Task A_slow_response_ends_on_the_timeout()
    {
        await using var server = new LocalServer(LocalServer.Http("200 OK", delay: TimeSpan.FromSeconds(30)));
        var watch = Stopwatch.StartNew();

        var observation = await Runner.RunAsync(LocalServer.Probe(ProbeType.Http, $"http://localhost:{server.Port}/", timeoutSeconds: 1), Ct);

        Assert.Equal(new Observation(ProbeOutcome.Fail, ProbeErrors.Timeout), observation);
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3));
    }

    /// <summary>Cible du jeu de charge (REC33) : latence tenue, délai dépassé au-delà, rien dans le journal de la prise.</summary>
    [Fact]
    public async Task The_load_target_answers_after_the_requested_delay()
    {
        var device = new Pm1Simulator.Pm1Device();
        await using var target = Pm1Simulator.Pm1Simulator.Create(device, "http://127.0.0.1:0");
        await target.StartAsync(Ct);
        var url = target.Urls.Single();
        var watch = Stopwatch.StartNew();

        var slow = await Runner.RunAsync(LocalServer.Probe(ProbeType.Http, $"{url}/delay/300"), Ct);
        var elapsed = watch.Elapsed;
        var late = await Runner.RunAsync(LocalServer.Probe(ProbeType.Http, $"{url}/delay/3000", timeoutSeconds: 1), Ct);

        Assert.Equal(new Observation(ProbeOutcome.Pass, null, 200), slow);
        Assert.InRange(elapsed, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(3));
        Assert.Equal(new Observation(ProbeOutcome.Fail, ProbeErrors.Timeout), late);
        Assert.Empty(device.Requests);
    }

    [Fact]
    public async Task Tcp_tests_only_the_connection()
    {
        await using var server = new LocalServer((_, _) => Task.CompletedTask);

        var observation = await Runner.RunAsync(LocalServer.Probe(ProbeType.Tcp, "nas.lan", server.Port), Ct);

        Assert.Equal(new Observation(ProbeOutcome.Pass), observation);
    }

    [Fact]
    public async Task An_out_of_range_http_status_is_a_protocol_error()
    {
        await using var server = new LocalServer(LocalServer.Http("999 Hors norme"));

        var observation = await Runner.RunAsync(LocalServer.Probe(ProbeType.Http, $"http://localhost:{server.Port}/"), Ct);

        Assert.Equal(new Observation(ProbeOutcome.Fail, ProbeErrors.HttpProtocol), observation);
    }

    [Fact]
    public async Task The_certificate_chain_policy_downloads_nothing()
    {
        await using var issuerSite = new LocalServer(LocalServer.Http("200 OK"));
        using var leaf = LocalServer.IssuedCertificate($"http://127.0.0.1:{issuerSite.Port}/ca.cer");
        using var chain = new X509Chain { ChainPolicy = ProbeRunner.ChainPolicy() };

        Assert.False(chain.Build(leaf));
        Assert.Equal(0, issuerSite.Connections); // ni émetteur (AIA) ni révocation : aucune adresse hors politique
    }

    [Fact]
    public async Task Tcp_reports_a_closed_port()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        // Windows retente un SYN refusé sur la boucle locale pendant environ 2 s : délai de 5 s.
        var observation = await Runner.RunAsync(LocalServer.Probe(ProbeType.Tcp, "nas.lan", port, timeoutSeconds: 5), Ct);

        Assert.Equal(new Observation(ProbeOutcome.Fail, ProbeErrors.ConnectionRefused), observation);
    }

    [Fact]
    public async Task Tls_reads_an_untrusted_certificate_without_trusting_it()
    {
        using var certificate = LocalServer.Certificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(20));
        await using var server = new LocalServer((_, _) => Task.CompletedTask, certificate);

        var observation = await Runner.RunAsync(LocalServer.Probe(ProbeType.Tls, "localhost", server.Port), Ct);

        Assert.Equal((ProbeOutcome.Fail, ProbeErrors.TlsUntrusted), (observation.Outcome, observation.ErrorCode));
        Assert.Equal(new DateTimeOffset(certificate.NotAfter.ToUniversalTime()), observation.TlsNotAfter);
        Assert.Equal(certificate.GetCertHashString(HashAlgorithmName.SHA256), observation.Fingerprint);
    }

    [Fact]
    public async Task Tls_reports_an_expired_certificate()
    {
        using var certificate = LocalServer.Certificate(DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1));
        await using var server = new LocalServer((_, _) => Task.CompletedTask, certificate);

        var observation = await Runner.RunAsync(LocalServer.Probe(ProbeType.Tls, "localhost", server.Port), Ct);

        Assert.Equal((ProbeOutcome.Fail, ProbeErrors.TlsExpired), (observation.Outcome, observation.ErrorCode));
        Assert.NotNull(observation.TlsNotAfter);
    }

    [Fact]
    public async Task A_failed_tls_negotiation_invents_no_expiry()
    {
        await using var server = new LocalServer(async (stream, ct) => await stream.WriteAsync("SSH-2.0-OpenSSH\r\n"u8.ToArray(), ct));

        var observation = await Runner.RunAsync(LocalServer.Probe(ProbeType.Tls, "localhost", server.Port), Ct);

        Assert.Equal(new Observation(ProbeOutcome.Fail, ProbeErrors.TlsHandshake), observation);
    }

    [Fact]
    public async Task The_policy_is_checked_before_any_connection()
    {
        var policy = new TargetPolicy([IPNetwork.Parse("192.0.2.0/24")], ["invalid"], [(80, 80)]);
        var runner = new ProbeRunner(policy.CheckAsync, TimeProvider.System);

        // Refus de la politique : non concluant, jamais un échec de la cible.
        Assert.Equal(new Observation(ProbeOutcome.ErrorInternal, ProbeErrors.AddressNotAllowed),
            await runner.RunAsync(LocalServer.Probe(ProbeType.Http, "http://127.0.0.1/"), Ct));
        Assert.Equal(ProbeErrors.DnsNotFound, (await runner.RunAsync(LocalServer.Probe(ProbeType.Http, "http://introuvable.invalid/"), Ct)).ErrorCode);
        Assert.Equal(ProbeErrors.PortNotAllowed, (await runner.RunAsync(LocalServer.Probe(ProbeType.Tcp, "192.0.2.1", 22), Ct)).ErrorCode);
    }

    [Theory]
    [InlineData(ProbeType.Tcp, "nas.lan")]
    [InlineData(ProbeType.Http, "http://nas.lan/")]
    public async Task An_unexpected_error_is_left_to_the_scheduler(ProbeType type, string target)
    {
        var runner = new ProbeRunner((_, _) => throw new InvalidOperationException("panne interne"), TimeProvider.System);

        await Assert.ThrowsAnyAsync<Exception>(() => runner.RunAsync(LocalServer.Probe(type, target, type == ProbeType.Http ? null : 443), Ct));
    }
}
