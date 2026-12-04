using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Data.Sqlite;

namespace HomeOps.Connector.Tests;

/// <summary>Certificats autosignés des tests, comme ceux du lab ; clé persistée pour SChannel côté client.</summary>
static class Certificates
{
    public static X509Certificate2 Create(string name, string usage, X509Certificate2? issuer = null,
        Action<CertificateRequest>? configure = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(usage)], false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        request.CertificateExtensions.Add(san.Build());
        configure?.Invoke(request);
        // Un certificat émis ne peut pas survivre à son émetteur.
        var from = DateTimeOffset.UtcNow.AddMinutes(-5);
        var to = issuer is null ? DateTimeOffset.UtcNow.AddDays(1) : new DateTimeOffset(issuer.NotAfter).AddMinutes(-1);
        using var certificate = issuer is null
            ? request.CreateSelfSigned(from, to)
            : request.Create(issuer, from, to, RandomNumberGenerator.GetBytes(8)).CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    public const string ServerAuth = "1.3.6.1.5.5.7.3.1";
    public const string ClientAuth = "1.3.6.1.5.5.7.3.2";
}

/// <summary>Connecteur réel sur Kestrel (mTLS sur un port, santé en clair sur l'autre), branché sur un faux Docker.</summary>
sealed class ConnectorHost : IAsyncDisposable
{
    public X509Certificate2 Server { get; private init; } = Certificates.Create("connector", Certificates.ServerAuth);
    public X509Certificate2 Client { get; private init; } = Certificates.Create("homeops-worker", Certificates.ClientAuth);
    public WebApplication App { get; private set; } = null!;
    public string Directory { get; private set; } = null!;
    public Uri Api { get; private set; } = null!;
    public Uri Health { get; private set; } = null!;
    public string JournalPath => Path.Combine(Directory, "journal.db");

    ConnectorHost() { }

    /// <param name="restarted">Connecteur arrêté à relancer à l'identique : même journal, mêmes certificats, même port.</param>
    public static async Task<ConnectorHost> StartAsync(FakeDocker docker, IEnumerable<string> allowlist, string? directory = null,
        int actionTimeoutSeconds = 25, ConnectorHost? restarted = null)
    {
        directory ??= restarted?.Directory ?? System.IO.Directory.CreateTempSubdirectory("homeops-connector-").FullName;
        var host = restarted is null
            ? new ConnectorHost { Directory = directory }
            : new ConnectorHost { Directory = directory, Server = restarted.Server, Client = restarted.Client };
        File.WriteAllText(Path.Combine(directory, "server.crt"), host.Server.ExportCertificatePem());
        File.WriteAllText(Path.Combine(directory, "server.key"), host.Server.GetECDsaPrivateKey()!.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(Path.Combine(directory, "clients.crt"), host.Client.ExportCertificatePem());
        File.WriteAllLines(Path.Combine(directory, "allowlist"), ["# conteneurs autorisés", .. allowlist]);
        var app = ConnectorApp.Create([
            "--Connector:Allowlist=" + Path.Combine(directory, "allowlist"),
            "--Connector:ClientCertificates=" + Path.Combine(directory, "clients.crt"),
            "--Connector:Journal=" + host.JournalPath,
            "--Connector:DockerSocket=" + docker.Socket,
            "--Connector:ActionTimeoutSeconds=" + actionTimeoutSeconds,
            $"--Kestrel:Endpoints:Api:Url=https://127.0.0.1:{restarted?.Api.Port ?? 0}",
            "--Kestrel:Endpoints:Api:Certificate:Path=" + Path.Combine(directory, "server.crt"),
            "--Kestrel:Endpoints:Api:Certificate:KeyPath=" + Path.Combine(directory, "server.key"),
            "--Kestrel:Endpoints:Health:Url=http://127.0.0.1:0",
            "--Logging:LogLevel:Default=Warning",
        ]);
        await app.StartAsync();
        var urls = app.Urls.Select(u => new Uri(u)).ToList();
        (host.App, host.Api, host.Health) = (app, urls.Single(u => u.Scheme == "https"), urls.Single(u => u.Scheme == "http"));
        return host;
    }

    /// <summary>Journal réputé créé à cette date : volume recréé, ou journal antérieur aux demandes d'un test.</summary>
    public void JournalCreated(DateTime utc)
    {
        using var connection = new SqliteConnection($"Data Source={JournalPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE journal SET created_at = $at";
        command.Parameters.AddWithValue("$at", utc.ToUniversalTime().ToString("O"));
        command.ExecuteNonQuery();
    }

    /// <summary>Client HTTPS qui épingle le certificat du connecteur et présente, ou non, un certificat client.</summary>
    public HttpClient CreateClient(X509Certificate2? client)
    {
        var handler = new SocketsHttpHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            certificate?.GetCertHashString(HashAlgorithmName.SHA256) == Server.GetCertHashString(HashAlgorithmName.SHA256);
        // Hors ligne : le client ne cherche pas lui-même l'émetteur de son certificat (seul le connecteur est observé).
        if (client is not null)
            handler.SslOptions.ClientCertificateContext = SslStreamCertificateContext.Create(client, null, offline: true);
        return new HttpClient(handler) { BaseAddress = Api };
    }

    public static Task<HttpResponseMessage> PostOperation(HttpClient client, Guid id, string containerId, string action,
        string? hash = null) =>
        client.PostAsJsonAsync("/v1/operations", new
        {
            operationId = id,
            containerId,
            action,
            requestHash = hash ?? Convert.ToHexStringLower(SHA256.HashData(id.ToByteArray())),
        });

    public async ValueTask DisposeAsync() => await App.DisposeAsync();
}
