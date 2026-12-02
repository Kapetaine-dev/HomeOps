using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using HomeOps.Data.Monitoring;

namespace HomeOps.Worker.Notifications;

public enum DeliveryOutcome { Sent, Retry, Failed, Unknown }

/// <summary>Issue d'une tentative, avec un code nettoyé (REQ-N02) : jamais le texte du serveur ni un secret.</summary>
public sealed record Delivery(DeliveryOutcome Outcome, string? Error = null);

public sealed record Mail(string To, string Subject, string Body, string MessageId, DateTimeOffset Date);

/// <summary>
/// Client SMTP minimal (RFC 5321) : STARTTLS ou TLS implicite au certificat vérifié, AUTH PLAIN, un seul destinataire,
/// corps texte UTF-8 en base64. Il sait si le message a pu être accepté : une coupure après la fin des données donne
/// UNKNOWN (une relance peut créer un doublon, DEC11) ; avant, la tentative peut être refaite sans doublon (spec §9).
/// </summary>
public sealed class SmtpMailer(SmtpSettings settings)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    // Un relais peut analyser le message avant d'accepter : attendre plus longtemps évite un doublon par relance.
    private static readonly TimeSpan AcceptanceTimeout = TimeSpan.FromMinutes(2);

    public async Task<Delivery> SendAsync(Mail mail, CancellationToken stopping)
    {
        string password;
        try
        {
            password = settings.PasswordFile is { } file ? (await File.ReadAllTextAsync(file, stopping)).TrimEnd('\r', '\n') : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Delivery(DeliveryOutcome.Retry, "SMTP_SECRET");
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(Timeout);
        var ct = timeout.Token;
        var submitted = false;
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(settings.Host!, settings.Port, ct);
            Stream stream = client.GetStream();
            if (settings.Mode == SmtpMode.Tls)
                stream = await SecureAsync(stream, ct);
            await ReplyAsync(stream, 220, ct);
            await CommandAsync(stream, $"EHLO {settings.Domain}", 250, ct);
            if (settings.Mode == SmtpMode.StartTls)
            {
                await CommandAsync(stream, "STARTTLS", 220, ct);
                stream = await SecureAsync(stream, ct);
                await CommandAsync(stream, $"EHLO {settings.Domain}", 250, ct);
            }
            if (settings.User is { } user)
            {
                await CommandAsync(stream, "AUTH PLAIN " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"\0{user}\0{password}")), 235, ct);
            }
            await CommandAsync(stream, $"MAIL FROM:<{settings.Sender}>", 250, ct);
            await CommandAsync(stream, $"RCPT TO:<{mail.To}>", 250, ct);
            await CommandAsync(stream, "DATA", 354, ct);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(Compose(mail, settings.Sender!)), ct);
            submitted = true;
            timeout.CancelAfter(AcceptanceTimeout);
            await ReplyAsync(stream, 250, ct);
            try
            {
                await CommandAsync(stream, "QUIT", 221, ct);
            }
            catch (Exception e) when (e is IOException or SmtpReplyException or OperationCanceledException)
            {
                // Message déjà accepté : la fin de session est sans conséquence.
            }
            return new Delivery(DeliveryOutcome.Sent);
        }
        catch (SmtpReplyException e)
        {
            return new Delivery(e.Code >= 500 ? DeliveryOutcome.Failed : DeliveryOutcome.Retry, $"SMTP_{e.Code}");
        }
        catch (Exception e) when (!stopping.IsCancellationRequested && (e is IOException or SocketException or AuthenticationException or OperationCanceledException))
        {
            // Après la fin des données, le relais a pu accepter le message avant de couper : statut incertain.
            return submitted
                ? new Delivery(DeliveryOutcome.Unknown, Outbox.Uncertain)
                : new Delivery(DeliveryOutcome.Retry, e switch
                {
                    AuthenticationException => "SMTP_TLS",
                    OperationCanceledException => "SMTP_TIMEOUT",
                    _ => "SMTP_CONNECTION",
                });
        }
    }

    /// <summary>Message RFC 5322 terminé par la ligne « . » ; en-têtes encodés, corps en base64 : aucune injection possible.</summary>
    internal static string Compose(Mail mail, string from)
    {
        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes(mail.Body.ReplaceLineEndings("\r\n")), Base64FormattingOptions.InsertLineBreaks);
        return $"Date: {mail.Date.UtcDateTime.ToString("ddd, dd MMM yyyy HH:mm:ss '+0000'", CultureInfo.InvariantCulture)}\r\n"
            + $"From: HomeOps <{from}>\r\nTo: <{mail.To}>\r\nSubject: {EncodeHeader(mail.Subject)}\r\nMessage-ID: {mail.MessageId}\r\n"
            + "MIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n"
            + body + "\r\n.\r\n";
    }

    /// <summary>Mots encodés RFC 2047 de 75 caractères au plus, coupés entre deux caractères.</summary>
    private static string EncodeHeader(string value)
    {
        List<string> words = [];
        var chunk = new StringBuilder();
        foreach (var rune in value.EnumerateRunes())
        {
            if (Encoding.UTF8.GetByteCount(chunk.ToString() + rune) > 45)
            {
                words.Add(chunk.ToString());
                chunk.Clear();
            }
            chunk.Append(rune);
        }
        words.Add(chunk.ToString());
        return string.Join("\r\n ", words.Select(w => $"=?utf-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(w))}?="));
    }

    private async Task<Stream> SecureAsync(Stream stream, CancellationToken ct)
    {
        var tls = new SslStream(stream);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = settings.Host }, ct);
        return tls;
    }

    private static async Task CommandAsync(Stream stream, string command, int expected, CancellationToken ct)
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes(command + "\r\n"), ct);
        await ReplyAsync(stream, expected, ct);
    }

    /// <summary>Lit une réponse, éventuellement sur plusieurs lignes (« 250-… » puis « 250 … »).</summary>
    private static async Task ReplyAsync(Stream stream, int expected, CancellationToken ct)
    {
        string line;
        do
            line = await ReadLineAsync(stream, ct);
        while (line.Length > 3 && line[3] == '-');
        if (line.Length < 3 || !int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code))
            throw new IOException("Réponse SMTP invalide.");
        if (code != expected && !(expected == 250 && code == 251))
            throw new SmtpReplyException(code);
    }

    /// <summary>Lecture octet par octet : rien n'est mis en tampon avant le passage en TLS.</summary>
    private static async Task<string> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        var line = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(one, ct) == 0)
                throw new IOException("Connexion SMTP fermée.");
            if (one[0] == '\n')
                return Encoding.ASCII.GetString([.. line]).TrimEnd('\r');
            if (line.Count == 1_000)
                throw new IOException("Ligne SMTP trop longue.");
            line.Add(one[0]);
        }
    }

    private sealed class SmtpReplyException(int code) : Exception($"Réponse SMTP {code}.")
    {
        public int Code { get; } = code;
    }
}
