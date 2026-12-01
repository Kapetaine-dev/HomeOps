using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using HomeOps.Data;
using HomeOps.Data.Monitoring;

namespace HomeOps.Worker.Probes;

/// <summary>Constat d'une tentative, sans durée ni horodatage (posés par l'ordonnanceur).</summary>
public sealed record Observation(ProbeOutcome Outcome, string? ErrorCode = null, short? HttpStatus = null,
    DateTimeOffset? TlsNotAfter = null, string? Fingerprint = null);

/// <summary>Résout et contrôle une cible avant toute connexion : la politique réseau en production (DEC12).</summary>
public delegate Task<(IPAddress[] Addresses, TargetError? Error)> TargetResolver(TargetAddress target, CancellationToken ct);

/// <summary>
/// Exécute une tentative de sonde (REQ-P01 à P05), bornée par son délai. La connexion se fait toujours à une adresse
/// validée par la politique, nom d'hôte et SNI conservés (spec §15.1) ; aucune redirection n'est suivie.
/// </summary>
public sealed class ProbeRunner(TargetResolver resolve, TimeProvider clock)
{
    public async Task<Observation> RunAsync(Probe probe, CancellationToken stopping)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(TimeSpan.FromSeconds(probe.TimeoutSeconds));
        var tls = new TlsCapture();
        try
        {
            return probe.Type switch
            {
                ProbeType.Http => await HttpAsync(probe, tls, timeout.Token),
                ProbeType.Tcp => await TcpAsync(probe, timeout.Token),
                _ => await TlsAsync(probe, tls, timeout.Token),
            };
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            return Fail(ProbeErrors.Timeout);
        }
        catch (Exception e) when (Classify(e) is { } code)
        {
            // Refus de la politique : HomeOps n'a pas le droit de conclure, ce n'est pas une panne de la cible (REQ-P09).
            if (ProbeErrors.IsPolicyRefusal(code))
                return new Observation(ProbeOutcome.ErrorInternal, code);
            // Échec de négociation après lecture du certificat : le motif de validation est plus précis.
            return Fail(code == ProbeErrors.TlsHandshake && tls.Errors != SslPolicyErrors.None ? tls.Code(clock.GetUtcNow()) : code);
        }
    }

    /// <summary>GET sans corps lu ni redirection suivie ; HTTPS vérifie la chaîne et le nom (REQ-P01, REQ-P02).</summary>
    private async Task<Observation> HttpAsync(Probe probe, TlsCapture tls, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectCallback = async (context, token) => new NetworkStream(
                await ConnectAsync(new TargetAddress(context.DnsEndPoint.Host.Trim('[', ']'), context.DnsEndPoint.Port), token), ownsSocket: true),
            SslOptions =
            {
                CertificateChainPolicy = ChainPolicy(),
                RemoteCertificateValidationCallback = (_, certificate, _, errors) => tls.Accept(certificate, errors),
            },
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, probe.Target);
        request.Headers.UserAgent.ParseAdd("HomeOps");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var status = (int)response.StatusCode;
        if (status is < 100 or > 599)
            return Fail(ProbeErrors.HttpProtocol); // .NET accepte jusqu'à 999 ; un statut HTTP s'arrête à 599
        return status == probe.ExpectedStatus
            ? new Observation(ProbeOutcome.Pass, HttpStatus: (short)status)
            : new Observation(ProbeOutcome.Fail, ProbeErrors.HttpStatus, (short)status);
    }

    /// <summary>Établissement de connexion seul, puis fermeture : aucun protocole présumé (REQ-P03).</summary>
    private async Task<Observation> TcpAsync(Probe probe, CancellationToken ct)
    {
        using var socket = await ConnectAsync(new TargetAddress(probe.Target, probe.Port!.Value), ct);
        return new Observation(ProbeOutcome.Pass);
    }

    /// <summary>
    /// Relève l'expiration et les erreurs de validation du certificat présenté (REQ-P04). Il est inspecté même invalide :
    /// rien n'est envoyé sur cette connexion, qui n'est jamais tenue pour fiable.
    /// </summary>
    private async Task<Observation> TlsAsync(Probe probe, TlsCapture tls, CancellationToken ct)
    {
        using var socket = await ConnectAsync(new TargetAddress(probe.Target, probe.Port!.Value), ct);
        await using var stream = new SslStream(new NetworkStream(socket, ownsSocket: false));
        try
        {
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = probe.Sni ?? probe.Target,
                CertificateChainPolicy = ChainPolicy(),
                RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                {
                    tls.Accept(certificate, errors);
                    return true;
                },
            }, ct);
        }
        catch (Exception e) when (e is AuthenticationException or IOException)
        {
            // Négociation impossible : aucune date d'expiration n'est fabriquée (spec §9).
            return Fail(ProbeErrors.TlsHandshake);
        }
        if (tls.Fingerprint is null)
            return Fail(ProbeErrors.TlsHandshake);
        return new Observation(tls.Errors == SslPolicyErrors.None ? ProbeOutcome.Pass : ProbeOutcome.Fail,
            tls.Errors == SslPolicyErrors.None ? null : tls.Code(clock.GetUtcNow()), TlsNotAfter: tls.NotAfter, Fingerprint: tls.Fingerprint);
    }

    /// <summary>
    /// Chaîne vérifiée avec le seul magasin de confiance local : aucun téléchargement d'émetteur (AIA) ni de révocation,
    /// qui joindrait une adresse non contrôlée par la politique et déborderait le délai (spec §15.1). Un serveur qui
    /// n'envoie pas ses certificats intermédiaires est donc « non approuvé ».
    /// </summary>
    internal static X509ChainPolicy ChainPolicy() => new() { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck };

    /// <summary>Contrôle la cible puis se connecte à la première adresse validée qui répond.</summary>
    private async Task<Socket> ConnectAsync(TargetAddress target, CancellationToken ct)
    {
        var (addresses, error) = await resolve(target, ct);
        if (error is not null)
            throw new TargetRefusedException(error);
        SocketException? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, target.Port), ct);
                return socket;
            }
            catch (SocketException e)
            {
                socket.Dispose();
                last = e;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary>Code nettoyé d'une erreur réseau ; null pour une erreur inattendue, traitée en ERROR_INTERNAL.</summary>
    private static string? Classify(Exception e) => e switch
    {
        TargetRefusedException refused => refused.Error.Code,
        SocketException socket => socket.SocketErrorCode switch
        {
            SocketError.ConnectionRefused => ProbeErrors.ConnectionRefused,
            SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostDown => ProbeErrors.HostUnreachable,
            SocketError.TimedOut => ProbeErrors.Timeout,
            SocketError.ConnectionReset or SocketError.ConnectionAborted => ProbeErrors.ConnectionReset,
            _ => ProbeErrors.ConnectionFailed,
        },
        AuthenticationException => ProbeErrors.TlsHandshake,
        HttpRequestException { HttpRequestError: HttpRequestError.InvalidResponse or HttpRequestError.HttpProtocolError
            or HttpRequestError.ConfigurationLimitExceeded } => ProbeErrors.HttpProtocol,
        HttpRequestException or IOException when e.InnerException is { } inner => Classify(inner),
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => ProbeErrors.TlsHandshake,
        HttpRequestException or IOException => ProbeErrors.ConnectionReset,
        _ => null,
    };

    private static Observation Fail(string code) => new(ProbeOutcome.Fail, code);

    private sealed class TargetRefusedException(TargetError error) : Exception(error.Message)
    {
        public TargetError Error { get; } = error;
    }

    /// <summary>Certificat présenté et erreurs de validation vus pendant la négociation.</summary>
    private sealed class TlsCapture
    {
        public SslPolicyErrors Errors { get; private set; }
        public DateTimeOffset? NotAfter { get; private set; }
        public string? Fingerprint { get; private set; }

        public bool Accept(X509Certificate? certificate, SslPolicyErrors errors)
        {
            Errors = errors;
            if (certificate is X509Certificate2 presented)
                (NotAfter, Fingerprint) = (new DateTimeOffset(presented.NotAfter.ToUniversalTime()), presented.GetCertHashString(HashAlgorithmName.SHA256));
            return errors == SslPolicyErrors.None;
        }

        /// <summary>Motif le plus utile à l'administrateur : expiration, puis chaîne non approuvée, puis nom.</summary>
        public string Code(DateTimeOffset now) =>
            NotAfter < now ? ProbeErrors.TlsExpired
            : Errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors) ? ProbeErrors.TlsUntrusted
            : Errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) ? ProbeErrors.TlsNameMismatch
            : ProbeErrors.TlsHandshake;
    }
}
