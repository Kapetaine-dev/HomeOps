using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using HomeOps.Data;
using HomeOps.Data.Monitoring;
using HomeOps.Worker.Probes;

namespace HomeOps.Worker.Tests;

/// <summary>Serveur TCP local de test : chaque connexion acceptée est confiée au gestionnaire.</summary>
public sealed class LocalServer : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;
    private readonly Lock gate = new();
    private int active;
    private int connections;

    public LocalServer(Func<Stream, CancellationToken, Task> handle, X509Certificate2? certificate = null)
    {
        listener.Start();
        loop = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(stop.Token);
                }
                catch (Exception) when (stop.IsCancellationRequested)
                {
                    return; // arrêt : écoute fermée, quelle que soit l'exception levée
                }
                Interlocked.Increment(ref connections);
                _ = Task.Run(async () =>
                {
                    lock (gate)
                        MaxActive = Math.Max(MaxActive, ++active);
                    try
                    {
                        using (client)
                        {
                            Stream stream = client.GetStream();
                            if (certificate is not null)
                            {
                                var tls = new SslStream(stream);
                                await tls.AuthenticateAsServerAsync(certificate);
                                stream = tls;
                            }
                            await handle(stream, stop.Token);
                        }
                    }
                    catch
                    {
                        // Client parti ou négociation refusée : sans effet sur le test.
                    }
                    finally
                    {
                        lock (gate)
                            active--;
                    }
                });
            }
        });
    }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public int Connections => Volatile.Read(ref connections);
    public int MaxActive { get; private set; }

    /// <summary>Lit l'en-tête de la requête HTTP puis répond, après un délai éventuel.</summary>
    public static Func<Stream, CancellationToken, Task> Http(string statusLine, string headers = "", TimeSpan delay = default) =>
        async (stream, ct) =>
        {
            var buffer = new byte[4096];
            var read = 0;
            while (!Encoding.ASCII.GetString(buffer, 0, read).Contains("\r\n\r\n"))
                read += await stream.ReadAsync(buffer.AsMemory(read), ct);
            await Task.Delay(delay, ct);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {statusLine}\r\n{headers}Content-Length: 4\r\nConnection: close\r\n\r\nbody"), ct);
        };

    /// <summary>Certificat autosigné pour localhost ; exporté puis rechargé, comme l'exige SChannel côté serveur.</summary>
    public static X509Certificate2 Certificate(DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var created = request.CreateSelfSigned(notBefore, notAfter);
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
    }

    /// <summary>Certificat signé par une autorité inconnue, avec l'adresse de téléchargement de celle-ci (AIA).</summary>
    public static X509Certificate2 IssuedCertificate(string issuerUrl)
    {
        var now = DateTimeOffset.UtcNow;
        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var caRequest = new CertificateRequest("CN=HomeOps test CA", caKey, HashAlgorithmName.SHA256);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var ca = caRequest.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(null, [issuerUrl]));
        return request.Create(ca, now.AddDays(-1), now.AddDays(20), [1, 2, 3, 4]);
    }

    /// <summary>Résolution de test : toute cible mène au serveur local, comme une politique qui l'autoriserait.</summary>
    public static readonly TargetResolver Loopback = (_, _) => Task.FromResult<(IPAddress[], TargetError?)>(([IPAddress.Loopback], null));

    public static Probe Probe(ProbeType type, string target, int? port = null, int timeoutSeconds = 2) => new()
    {
        Id = Guid.CreateVersion7(), ServiceId = Guid.Empty, Name = "Sonde", Type = type, Target = target, Port = port,
        ExpectedStatus = type == ProbeType.Http ? (short)200 : null, IntervalSeconds = type == ProbeType.Tls ? 3600 : 60,
        TimeoutSeconds = timeoutSeconds, FailThreshold = 3, SuccessThreshold = 2, Revision = 1,
    };

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        listener.Stop();
        await loop;
        stop.Dispose();
    }
}
