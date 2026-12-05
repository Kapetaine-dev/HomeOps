using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using HomeOps.Data.Monitoring;

namespace HomeOps.Worker.Probes;

/// <summary>
/// Connexion à une cible contrôlée par la politique réseau (DEC12, REQ-SEC04) et code nettoyé d'une erreur réseau, communs
/// aux sondes et à la prise énergétique : jamais de connexion à une adresse non validée.
/// </summary>
internal static class TargetConnection
{
    /// <summary>Contrôle la cible puis se connecte à la première adresse validée qui répond.</summary>
    public static async Task<Socket> ConnectAsync(TargetResolver resolve, TargetAddress target, CancellationToken ct)
    {
        var (addresses, error) = await resolve(target, ct);
        if (error is not null)
            throw new RefusedException(error);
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
    public static string? Classify(Exception e) => e switch
    {
        RefusedException refused => refused.Error.Code,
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

    private sealed class RefusedException(TargetError error) : Exception(error.Message)
    {
        public TargetError Error { get; } = error;
    }
}
