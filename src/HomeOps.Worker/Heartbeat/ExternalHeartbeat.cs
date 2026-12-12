namespace HomeOps.Worker.Heartbeat;

/// <summary>
/// Observateur extérieur (spec §19.1, REQ-OPS01) : HomeOps:Heartbeat:UrlFile désigne le fichier secret de l'adresse à
/// appeler, vide pour ne rien envoyer ; HomeOps:Heartbeat:ReadinessUrl, la readiness du Web. L'adresse n'est jamais
/// journalisée : son hôte seul.
/// </summary>
public sealed record HeartbeatSettings(Uri? Url, Uri Readiness)
{
    public static HeartbeatSettings From(IConfiguration configuration)
    {
        var lab = configuration["HomeOps:Environment"] is "lab";
        var readiness = new Uri(configuration["HomeOps:Heartbeat:ReadinessUrl"] ?? "http://web:8080/health/ready");
        if (configuration["HomeOps:Heartbeat:UrlFile"] is not { Length: > 0 } file)
            return new HeartbeatSettings(null, readiness);
        if (!File.Exists(file))
            throw new FileNotFoundException($"HomeOps:Heartbeat:UrlFile : fichier introuvable ({file}).");
        var text = File.ReadAllText(file).Trim();
        if (text.Length == 0)
            return new HeartbeatSettings(null, readiness);
        // Message sans la valeur lue : elle est secrète.
        return Uri.TryCreate(text, UriKind.Absolute, out var url) && url.UserInfo.Length == 0
            && (url.Scheme == Uri.UriSchemeHttps || (lab && url.Scheme == Uri.UriSchemeHttp))
            ? new HeartbeatSettings(url, readiness)
            : throw new FormatException("HomeOps:Heartbeat:UrlFile : attendu une URL https:// sans identifiants (http:// admis dans le lab).");
    }
}

/// <summary>
/// Heartbeat externe (spec §19.1, REC35) : toutes les 60 s, un appel à l'observateur, seulement si la readiness du Web
/// répond 200, c'est-à-dire base joignable, schéma à jour et worker vivant. Il ne dépend ni des services surveillés ni de la
/// prise. Sans signal pendant 180 s, l'observateur alerte l'exploitant. Une panne n'est journalisée qu'à son début.
/// </summary>
public sealed class ExternalHeartbeat(HeartbeatSettings settings, HttpClient http, TimeProvider clock, ILogger<ExternalHeartbeat> logger)
    : BackgroundService
{
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private string? failure;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (settings.Url is not { } url)
        {
            logger.LogWarning("Heartbeat externe désactivé : aucune adresse d'observateur (HomeOps:Heartbeat:UrlFile).");
            return;
        }
        logger.LogInformation("Heartbeat externe vers {Host}, toutes les {Period} s.", url.Host, Period.TotalSeconds);
        // Premier signal après une période : au démarrage de la pile, le Web n'est pas encore prêt.
        using var timer = new PeriodicTimer(Period, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await BeatAsync(url, stoppingToken);
    }

    /// <summary>Un tour : renvoie la cause de l'absence d'envoi, ou null si l'observateur a reçu le signal.</summary>
    internal async Task<string?> BeatAsync(Uri url, CancellationToken ct)
    {
        var cause = await CallAsync(settings.Readiness, "readiness du Web", ct) ?? await CallAsync(url, $"observateur {url.Host}", ct);
        if (cause != failure)
        {
            if (cause is null)
                logger.LogInformation("Heartbeat externe rétabli.");
            else
                logger.LogError("Heartbeat externe non envoyé : {Cause}.", cause);
        }
        return failure = cause;
    }

    private async Task<string?> CallAsync(Uri address, string what, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            return response.IsSuccessStatusCode ? null : $"{what} : HTTP {(int)response.StatusCode}";
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException)
        {
            // Type et erreur réseau seulement : le message d'une exception peut contenir l'adresse.
            return $"{what} : {(e is OperationCanceledException ? "délai dépassé" : (e as HttpRequestException)?.HttpRequestError.ToString())}";
        }
    }
}
