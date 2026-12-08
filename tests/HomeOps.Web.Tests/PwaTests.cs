using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HomeOps.Data.Tests;

namespace HomeOps.Web.Tests;

/// <summary>
/// REC25 (en partie), PWA (REQ-U04, REQ-U05) : manifeste et icônes locaux, servis sans session ; le service worker ne garde que
/// des fichiers statiques anonymes, laisse passer les envois et les API sans les toucher et ne met rien en attente. Ces tests
/// lisent le texte du service worker sans l'exécuter : son comportement est vérifié au navigateur (ARB-R46).
/// </summary>
public sealed class PwaTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly string[] Kept = ["/offline.html", "/js/offline.js", "/css/site.css", "/js/theme.js", "/fonts/geist.woff2", "/icons/icon.svg"];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_manifest_and_its_icons_are_served_locally_without_a_session()
    {
        // Instance non initialisée : toute page mène à /setup, seuls les fichiers statiques anonymes répondent.
        await using var app = await TestApp.CreateAsync(pg);
        var anonymous = app.Browser();

        var response = await anonymous.GetAsync("/manifest.webmanifest", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/manifest+json", response.Content.Headers.ContentType?.MediaType);
        var manifest = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        string? Text(string name) => manifest.GetProperty(name).GetString();
        Assert.Equal(("/", "HomeOps", "fr", "/", "/", "standalone"),
            (Text("id"), Text("name"), Text("lang"), Text("start_url"), Text("scope"), Text("display")));
        var icons = manifest.GetProperty("icons").EnumerateArray()
            .Select(i => (Src: i.GetProperty("src").GetString()!, Type: i.GetProperty("type").GetString()!, Sizes: i.GetProperty("sizes").GetString()!,
                Purpose: i.TryGetProperty("purpose", out var p) ? p.GetString() : null))
            .ToList();
        Assert.Contains(icons, i => i is { Sizes: "512x512", Purpose: "maskable" });
        Assert.Contains(icons, i => i is { Sizes: "192x192", Purpose: null });
        foreach (var (src, type, sizes, _) in icons.Append(("/icons/icon-180.png", "image/png", "180x180", null)))
        {
            var file = await anonymous.GetAsync(src, Ct);
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
            Assert.Equal(type, file.Content.Headers.ContentType?.MediaType);
            if (sizes == "any") continue;
            var png = await file.Content.ReadAsByteArrayAsync(Ct);
            Assert.Equal(sizes, $"{BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16))}x{BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20))}");
        }
    }

    [Fact]
    public async Task The_service_worker_keeps_only_anonymous_static_files_and_queues_nothing()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var anonymous = app.Browser();

        var response = await anonymous.GetAsync("/sw.js", Ct);
        var script = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
        var kept = Regex.Matches(Regex.Match(script, @"const kept = \[(.*?)\];").Groups[1].Value, "'([^']+)'").Select(m => m.Groups[1].Value);
        Assert.Equal(Kept, kept);
        foreach (var path in Kept)
        {
            var file = await anonymous.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
            Assert.False(file.Headers.Contains("Set-Cookie"), path);
        }
        // Le nom du cache suit la page hors ligne et son script : les modifier impose un nouveau service worker, qui les recopie.
        var page = await Task.WhenAll(new[] { "/offline.html", "/js/offline.js" }.Select(path => anonymous.GetStringAsync(path, Ct)));
        var print = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(page).ReplaceLineEndings("\n"))))[..8];
        Assert.Contains($"const cache = 'homeops-{print}';", script);
        // Une navigation n'est jamais copiée : page hors ligne à la place d'une page demandée ; formulaire envoyé une seule fois,
        // puis retour par une lecture à la page de HomeOps qui le portait, à défaut l'accueil (ANO-124), avant le filtre des
        // lectures. Hors navigation, seules les lectures passent par le service worker ; deux écritures en cache, à l'installation
        // et pour un fichier gardé reçu en entier ; ni synchronisation différée, ni stockage où attendrait une action.
        Assert.Contains("const back = request.referrer.startsWith(location.origin + '/') ? request.referrer : '/';", script);
        Assert.Contains("const failed = request.method === 'GET' ? offline : () => Response.redirect(back, 303);", script);
        Assert.Contains("event.respondWith(fetch(request).then(response => response.status === 502 || response.status === 504 ? failed(response) : response, () => failed()));", script);
        Assert.Equal(2, Regex.Count(script, @"\bfetch\(")); // navigation et fichier gardé, chacun envoyé une fois : aucun nouvel essai
        Assert.InRange(script.IndexOf("if (request.mode === 'navigate') {"), 0, script.IndexOf("if (request.method !== 'GET') return;"));
        Assert.Contains("if (url.origin !== location.origin || !kept.includes(url.pathname)) return;", script);
        Assert.Contains("if (response.status === 200 && !response.redirected) {", script);
        Assert.Equal(2, Regex.Count(script, @"\.(put|add|addAll)\("));
        Assert.DoesNotMatch(@"\bsync\b|periodicsync|indexedDB|localStorage|postMessage", script);
    }

    [Fact]
    public async Task Reading_a_form_only_address_leads_home()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var browser = app.Browser();
        await app.InitializeAsync(browser);
        await TestApp.LoginAsync(browser);

        // Page réaffichée après un refus à l'adresse du formulaire, puis relue, au retour du réseau notamment (ANO-125).
        foreach (var path in new[] { $"/services/{Guid.NewGuid()}/interventions", "/settings/theme", "/auth/logout" })
        {
            var response = await browser.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/", response.Location());
        }
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await browser.PostAsync("/energy", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_offline_page_is_static_and_uses_only_kept_files()
    {
        await using var app = await TestApp.CreateAsync(pg);

        var browser = app.Browser();
        var page = await (await browser.GetAsync("/offline.html", Ct)).TextAsync();
        var retry = await browser.GetStringAsync("/js/offline.js", Ct);

        // Liens : fichiers gardés, contenu, et l'adresse demandée (vide), jamais / qui mènerait le kiosque à la connexion.
        var links = Regex.Matches(page, @"(?:src|href)=""([^""]*)""").Select(m => m.Groups[1].Value).ToList();
        Assert.All(links, link => Assert.True(link is "" or "#contenu" || Kept.Contains(link), link));
        Assert.Contains("""<a class="btn btn-primary" href="">Réessayer</a>""", page);
        Assert.Contains("""<a class="skip-link" href="#contenu">""", page);
        Assert.Contains("data-motion=\"reduced\"", page);
        Assert.Equal(["/js/theme.js", "/js/offline.js"], Regex.Matches(page, @"<script src=""([^""]+)""").Select(m => m.Groups[1].Value));
        Assert.Equal(2, Regex.Count(page, "<script"));
        Assert.DoesNotContain("style=", page);
        Assert.Contains("aucune action n'est mise en attente ni rejouée", page);
        // Retour du serveur sondé par une requête HEAD, que le service worker laisse au réseau, puis la page demandée rechargée.
        Assert.Contains("fetch('/manifest.webmanifest', { method: 'HEAD', cache: 'no-store' })", retry);
        Assert.Contains("location.reload()", retry);
    }

    [Fact]
    public async Task Pages_declare_the_manifest_the_icons_and_the_theme_color()
    {
        await using var app = await TestApp.CreateAsync(pg);

        var page = await (await app.Browser().GetAsync("/setup", Ct)).TextAsync();

        Assert.Contains("""<meta name="theme-color" content="#F5F6F8">""", page);
        Assert.Contains("""<link rel="manifest" href="/manifest.webmanifest">""", page);
        Assert.Contains("""<link rel="icon" href="/icons/icon.svg" type="image/svg+xml">""", page);
        Assert.Contains("""<link rel="apple-touch-icon" href="/icons/icon-180.png">""", page);
    }
}
