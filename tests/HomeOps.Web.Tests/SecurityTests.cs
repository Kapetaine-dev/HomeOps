using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HomeOps.Data;
using HomeOps.Data.Energy;
using HomeOps.Data.Tests;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace HomeOps.Web.Tests;

/// <summary>
/// REC28 (spec §15, §20.2) : campagne de sécurité sur toutes les routes et tous les formulaires, découverts dans
/// l'application : une route ou un champ ajouté y entre de lui-même, ou fait échouer la campagne.
/// </summary>
public sealed partial class SecurityTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Accès direct et rôles (REQ-SEC01, REQ-A08)

    [Fact]
    public async Task Every_route_refuses_a_visitor_and_a_kiosk_unless_it_is_open_to_them()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var (_, kiosk, ids) = await SeedAsync(app);
        var visitor = app.Browser();
        var routes = Routes(app);
        string[] open = [.. Anonymous, .. Kiosk];
        Assert.Equal(open.Order(), routes.Select(r => r.Key).Where(open.Contains).Order());
        Assert.True(routes.Length > 30, $"{routes.Length} routes découvertes");

        foreach (var route in routes.Where(r => !Anonymous.Contains(r.Key)))
        {
            var ofKiosk = Kiosk.Contains(route.Key);
            await RefusedAsync(visitor, route, ofKiosk ? "/kiosk/activate" : "/auth/login");
            if (!ofKiosk)
                await RefusedAsync(kiosk, route, "/auth/login");
        }

        async Task RefusedAsync(HttpClient browser, Route route, string login)
        {
            var response = await browser.SendAsync(new(new(route.Method), ids.Url(route)), Ct);
            Assert.True(route.IsApi
                ? response.StatusCode == HttpStatusCode.Unauthorized
                : response.StatusCode == HttpStatusCode.Redirect && response.Location()!.StartsWith(login), $"{route.Key} : {response.StatusCode}");
        }
    }

    [Fact]
    public async Task The_admin_session_does_not_open_the_kiosk_routes()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var (admin, _, ids) = await SeedAsync(app);

        foreach (var route in Routes(app).Where(r => Kiosk.Contains(r.Key)))
            Assert.Equal(route.IsApi ? HttpStatusCode.Unauthorized : HttpStatusCode.Redirect,
                (await admin.GetAsync(ids.Url(route), Ct)).StatusCode);
    }

    // CSRF (REQ-SEC01)

    [Fact]
    public async Task Every_write_needs_the_anti_forgery_token_of_its_own_session()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var (admin, _, ids) = await SeedAsync(app);
        var stolen = await Forms.TokenAsync(app.Browser(), "/auth/login");
        var before = await DumpAsync(app);
        var routes = Routes(app);
        Assert.All(routes, r => Assert.True(r.Method is "GET" or "POST", r.Key));

        foreach (var route in routes.Where(r => r.Method == "POST"))
        {
            var fields = await FieldsAsync(app, route, ids);
            foreach (var token in new[] { null, "jeton-forge", stolen })
            {
                var form = token is null ? fields : new(fields) { ["__RequestVerificationToken"] = token };
                var response = await admin.PostAsync(ids.Url(route), new FormUrlEncodedContent(form), Ct);
                // Sans corps : le refus vient du contrôle du jeton, pas de celui du formulaire.
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest && await response.Content.ReadAsStringAsync(Ct) == "",
                    $"{route.Key} : {response.StatusCode}");
            }
        }
        Assert.Equal(before, await DumpAsync(app));
    }

    // Lecture sans effet (REQ-API02)

    [Fact]
    public async Task Reading_any_page_changes_nothing_in_the_database()
    {
        // Horloge figée : seule écriture voulue d'une lecture, l'activité de la session n'est notée qu'une fois par minute.
        await using var app = await TestApp.CreateAsync(pg, clock: new TestClock(DateTimeOffset.UtcNow));
        var (admin, kiosk, ids) = await SeedAsync(app);
        var before = await DumpAsync(app);

        foreach (var route in Routes(app).Where(r => r.Method == "GET"))
        {
            var url = ids.Url(route);
            var response = await (Kiosk.Contains(route.Key) ? kiosk : admin).GetAsync(url, Ct);
            // Seules exceptions : initialisation close (404) et readiness sans worker (503).
            Assert.True(response.IsSuccessStatusCode || route.Pattern is "/setup" or "/health/ready", $"{route.Key} : {response.StatusCode}");
            await admin.GetAsync(url + "?confirm=stop&docker=queued&check=queued&notice=test-queued&error=duration&tab=probes", Ct);
        }
        // Adresse réservée aux formulaires, appelée par une autre méthode.
        foreach (var route in Routes(app).Where(r => r.Method == "POST"))
            foreach (var method in new[] { "GET", "HEAD", "PUT", "PATCH", "DELETE" })
                await admin.SendAsync(new(new(method), ids.Url(route)), Ct);

        Assert.Equal(before, await DumpAsync(app));
    }

    // XSS, en-têtes, hôtes (REQ-SEC02, REQ-SEC05)

    [Fact]
    public async Task Every_page_escapes_hostile_data_and_carries_the_security_headers()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var (admin, kiosk, ids) = await SeedAsync(app);
        var shown = 0;

        foreach (var route in Routes(app).Where(r => r.Method == "GET"))
            foreach (var query in new[] { "", "?tab=probes", $"?q={Uri.EscapeDataString(Hostile)}&returnUrl={Uri.EscapeDataString(Hostile)}" })
            {
                var request = new HttpRequestMessage(HttpMethod.Get, ids.Url(route) + query);
                request.Headers.Host = "pirate.example";
                request.Headers.Add("X-Forwarded-Host", "pirate.example");
                var response = await (Kiosk.Contains(route.Key) ? kiosk : admin).SendAsync(request, Ct);
                var body = await response.Content.ReadAsStringAsync(Ct);
                shown += body.Contains("x9-xss") ? 1 : 0;

                AssertHarmless(route, body);
                Assert.DoesNotContain("pirate.example", body + response.Location());
                Assert.Equal("default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'; object-src 'none'",
                    Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
                Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
                Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
                if (!route.Pattern.StartsWith("/health") && response.IsSuccessStatusCode)
                    Assert.True(response.Headers.CacheControl?.NoStore, $"{route.Key} : réponse conservable ({response.Headers.CacheControl})");
            }
        Assert.True(shown > 15, $"contenu hostile affiché {shown} fois seulement");
    }

    // Validation (REQ-SEC02, REQ-API01)

    [Fact]
    public async Task Every_field_of_every_form_survives_invalid_values()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var (admin, _, ids) = await SeedAsync(app);
        // Worker simulé : les envois valables vont au bout, au lieu de s'arrêter à un worker absent.
        await using var containers = await FakeWorker.StartAsync(app, _ => new(ContainerCheckState.Done, Observed: DockerState.Running));
        await using var plugs = await FakePlugWorker.StartAsync(app, (address, _) => address == "192.0.2.50" ? new("prise") : new(null, "TIMEOUT"));
        var blank = await TestApp.CreateAsync(pg);
        var failures = new List<string>();
        var tried = 0;

        foreach (var route in Routes(app).Where(r => r.Method == "POST"))
        {
            // Formulaires publics envoyés sans session, l'initialisation sur une instance vierge.
            var (target, browser, page) = route.Pattern == "/setup" ? (blank, blank.Browser(), "/setup")
                : Anonymous.Contains(route.Key) ? (app, app.Browser(), route.Pattern) : (app, admin, "/settings");
            foreach (var field in Names(route))
                foreach (var value in Invalid)
                {
                    await ResetAsync(app, ids);
                    var form = await FieldsAsync(target, route, ids);
                    form[field] = value;
                    var response = await browser.PostFormAsync(Url(route, ids, form), form, tokenPage: page);
                    tried++;
                    if ((int)response.StatusCode >= 500)
                        failures.Add($"{route.Key}, {field} = « {Head(value)} » : {(int)response.StatusCode}");
                    AssertHarmless(route, await response.Content.ReadAsStringAsync(Ct));
                    if (response.StatusCode == HttpStatusCode.Created)
                    {
                        await blank.DisposeAsync(); // identifiant inhabituel mais valable : instance initialisée, une autre la remplace
                        target = blank = await TestApp.CreateAsync(pg);
                        browser = blank.Browser();
                    }
                    if (route.Key == "POST /auth/login")
                        browser = app.Browser(); // connecté malgré une adresse de retour invalide : navigateur neuf
                }
        }
        await blank.DisposeAsync();
        Assert.Empty(failures);
        Assert.True(tried > 500, $"{tried} envois seulement");
        await using var db = app.Db();
        Assert.True(await db.Services.AnyAsync(s => s.Id == ids.Service, Ct));
    }

    [Fact]
    public async Task Every_parameter_of_every_page_survives_invalid_values()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var (admin, kiosk, ids) = await SeedAsync(app);
        var failures = new List<string>();

        foreach (var route in Routes(app).Where(r => r.Method == "GET"))
            foreach (var name in Names(route))
                foreach (var value in Invalid.Where(v => v.Length < 10_000))
                {
                    var response = await (Kiosk.Contains(route.Key) ? kiosk : admin)
                        .GetAsync($"{ids.Url(route)}?{name}={Uri.EscapeDataString(value)}", Ct);
                    if ((int)response.StatusCode >= 500)
                        failures.Add($"{route.Key}, {name} = « {Head(value)} » : {(int)response.StatusCode}");
                    AssertHarmless(route, await response.Content.ReadAsStringAsync(Ct));
                }
        Assert.Empty(failures);
    }

    [Theory]
    [InlineData("https://pirate.example/")]
    [InlineData("//pirate.example/")]
    [InlineData("/\\pirate.example/")]
    [InlineData("javascript:alert(1)")]
    public async Task A_return_address_never_leaves_homeops(string returnUrl)
    {
        await using var app = await TestApp.CreateAsync(pg);
        var browser = app.Browser();
        await app.InitializeAsync(browser);

        var login = await browser.PostFormAsync("/auth/login",
            new() { ["Login"] = TestApp.Login, ["Password"] = TestApp.Password, ["ReturnUrl"] = returnUrl });
        var theme = await browser.PostFormAsync("/settings/theme", new() { ["theme"] = "Dark", ["returnUrl"] = returnUrl }, tokenPage: "/settings");

        Assert.Equal("/", login.Location());
        Assert.Equal("/", theme.Location());
    }

    [Fact]
    public async Task A_request_body_is_limited_to_64_kib()
    {
        await using var app = await TestApp.CreateAsync(pg);

        Assert.Equal(64 * 1024, app.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits.MaxRequestBodySize);
    }

    // Erreurs (REQ-API01, REQ-SEC03)

    [Fact]
    public async Task Api_errors_follow_the_problem_details_contract()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var (admin, _, _) = await SeedAsync(app);

        await ProblemAsync(await app.Browser().GetAsync("/api/energy", Ct), 401, "SESSION_REQUIRED");
        await ProblemAsync(await app.Browser().GetAsync("/api/kiosk", Ct), 401, "SESSION_REQUIRED");
        await ProblemAsync(await admin.GetAsync($"/api/interventions/{Guid.NewGuid()}", Ct), 404, "NOT_FOUND");
        await ProblemAsync(await admin.GetAsync("/api/energy?period=1y", Ct), 400, "ENERGY_QUERY_INVALID");
    }

    [Fact]
    public async Task An_internal_error_shows_only_a_reference_found_in_the_logs()
    {
        var logs = new CapturedLogs();
        await using var app = await TestApp.CreateAsync(pg, configure: logs.Attach);
        var (admin, kiosk, _) = await SeedAsync(app);
        await using (var db = app.Db())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE incident RENAME TO incident_absent", Ct);

        var request = new HttpRequestMessage(HttpMethod.Get, "/incidents");
        request.Headers.Host = "homeops.example"; // HSTS n'est jamais envoyé pour localhost
        var page = await admin.SendAsync(request, Ct);
        var text = await page.TextAsync();
        var traceId = await ProblemAsync(await kiosk.GetAsync("/api/kiosk", Ct), 500, "INTERNAL_ERROR");

        Assert.Equal(HttpStatusCode.InternalServerError, page.StatusCode);
        Assert.StartsWith("HomeOps a rencontré une erreur.", text);
        Assert.DoesNotContain("incident", text);
        Assert.DoesNotContain("Exception", text);
        Assert.Equal("text/plain; charset=utf-8", page.Content.Headers.ContentType?.ToString());
        Assert.True(page.Headers.Contains("Content-Security-Policy"));
        Assert.True(page.Headers.Contains("Strict-Transport-Security"));
        Assert.Contains(logs.Lines, l => l.Contains(traceId));
        Assert.Contains(logs.Lines, l => l.Contains(text.Split("Référence : ")[1].Trim()));
    }

    /// <summary>REQ-OPS03 : chaque ligne écrite pendant une requête porte sa référence, imprimée par la console (portées).</summary>
    [Fact]
    public async Task Every_log_line_of_a_request_carries_its_reference()
    {
        var logs = new CapturedLogs();
        await using var app = await TestApp.CreateAsync(pg, configure: logs.Attach);
        var (admin, _, _) = await SeedAsync(app);
        await using (var db = app.Db())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE incident RENAME TO incident_absent", Ct);
        logs.Lines.Clear();

        var text = await (await admin.GetAsync("/incidents", Ct)).TextAsync();
        var reference = text.Split("Référence : ")[1].Trim();

        var console = app.Services.GetRequiredService<IOptionsMonitor<SimpleConsoleFormatterOptions>>().CurrentValue;
        Assert.Equal(ConsoleFormatterNames.Simple, app.Services.GetRequiredService<IOptionsMonitor<ConsoleLoggerOptions>>().CurrentValue.FormatterName);
        Assert.Contains(app.Services.GetServices<ILoggerProvider>(), p => p is ConsoleLoggerProvider);
        Assert.True(console.IncludeScopes);
        Assert.True(console.SingleLine);
        Assert.Contains(logs.Lines, l => l.Contains("incident_absent") || l.Contains("relation \"incident\""));
        Assert.All(logs.Lines, l => Assert.Contains($"RequestId:{reference}", l));
    }

    [Fact]
    public async Task An_unreachable_database_answers_503_without_detail()
    {
        await using var app = await TestApp.CreateAsync(pg, configure: b => b.UseSetting("ConnectionStrings:HomeOps",
            "Host=127.0.0.1;Port=1;Username=homeops_app;Password=mot-de-passe-base;Database=homeops"));

        var response = await app.Browser().GetAsync("/", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("127.0.0.1", await response.TextAsync());
    }

    [Theory]
    [InlineData("08006", true)] // connexion perdue
    [InlineData("57P01", true)] // serveur arrêté
    [InlineData("53300", true)] // connexions épuisées
    [InlineData("40P01", false)] // interblocage
    [InlineData("40001", false)] // sérialisation
    [InlineData("23514", false)] // contrainte
    public void Only_an_unreachable_database_answers_503(string sqlState, bool down)
    {
        var error = new Npgsql.PostgresException("essai", "ERROR", "ERROR", sqlState);

        Assert.Equal(down, Errors.IsDatabaseDown(error));
        Assert.Equal(down, Errors.IsDatabaseDown(new DbUpdateException("essai", error)));
    }

    private static async Task<string> ProblemAsync(HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal(status, problem.GetProperty("status").GetInt32());
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.NotEmpty(problem.GetProperty("title").GetString()!);
        Assert.False(problem.TryGetProperty("detail", out _) || problem.TryGetProperty("exception", out _));
        return problem.GetProperty("traceId").GetString()!;
    }

    // Secrets (REQ-SEC03) et audit (REQ-SEC06)

    [Fact]
    public async Task Secrets_appear_neither_in_pages_nor_in_logs_nor_in_clear_in_the_database()
    {
        const string wrong = "secret-errone-0123456789", plug = "mot-de-passe-prise-0123", renewed = "nouveau mot de passe solide";
        var logs = new CapturedLogs();
        await using var app = await TestApp.CreateAsync(pg, configure: logs.Attach);
        var seen = new List<string>();
        var admin = app.Browser();
        var kiosk = app.Browser();

        async Task PostAsync(HttpClient browser, string action, Dictionary<string, string> fields, string? page = null) =>
            await KeepAsync(await browser.PostFormAsync(action, fields, page));
        async Task KeepAsync(HttpResponseMessage response) =>
            seen.Add($"{response.RequestMessage!.RequestUri} {response.Location()} {await response.TextAsync()}");
        Task SetupAsync(string secret, string confirmation) => PostAsync(admin, "/setup", new()
        {
            ["Secret"] = secret, ["Login"] = TestApp.Login, ["Password"] = TestApp.Password, ["Confirmation"] = confirmation,
        });
        Task PasswordAsync(string current) => PostAsync(admin, "/profile/password",
            new() { ["CurrentPassword"] = current, ["NewPassword"] = renewed, ["Confirmation"] = renewed }, "/profile");
        async Task<string> RevisionAsync()
        {
            await using var db = app.Db();
            return (await db.LatestAsync(Ct)).Revision().ToString();
        }

        await SetupAsync(wrong, TestApp.Password);
        await SetupAsync(TestApp.BootstrapSecret, wrong);
        await SetupAsync(TestApp.BootstrapSecret, TestApp.Password);
        await PostAsync(admin, "/auth/login", new() { ["Login"] = TestApp.Login, ["Password"] = wrong });
        await PostAsync(kiosk, "/kiosk/activate", new() { ["KioskSecret"] = wrong });
        await PostAsync(kiosk, "/kiosk/activate", new() { ["KioskSecret"] = TestApp.KioskSecret });
        await PostAsync(admin, "/auth/login", new() { ["Login"] = TestApp.Login, ["Password"] = TestApp.Password });
        await using (var db = app.Db())
        {
            db.EnergySources.Add(new EnergySource { Id = Guid.NewGuid(), DeviceIdentity = "prise", Kind = EnergySourceKind.Real, ConfiguredAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }
        foreach (var path in new[] { "/settings/energy/test", "/settings/energy" })
            foreach (var enabled in new[] { "true", "false" }) // sans worker : testée refusée, désactivée enregistrée
                await PostAsync(admin, path, new()
                {
                    ["Energy.Enabled"] = enabled, ["Energy.Address"] = "192.0.2.50", ["Energy.Password"] = plug, ["Energy.Tariff"] = "0,25",
                    ["Energy.MaxPowerW"] = "3680", ["Energy.Revision"] = await RevisionAsync(),
                }, "/settings");
        await using (var db = app.Db())
            Assert.NotNull(await db.EnergySources.Select(s => s.CredentialProtected).SingleAsync(Ct));
        // Écriture d'un secret en échec : l'exception journalisée ne le dit pas non plus.
        await using (var db = app.Db())
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE admin_account ADD CONSTRAINT essai CHECK (password_hash LIKE 'x%') NOT VALID", Ct);
            await PasswordAsync(TestApp.Password);
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE admin_account DROP CONSTRAINT essai", Ct);
        }
        Assert.Contains(logs.Lines, l => l.Contains("23514"));
        await PasswordAsync(wrong);
        await PasswordAsync(TestApp.Password);
        await PostAsync(admin, "/auth/login", new() { ["Login"] = TestApp.Login, ["Password"] = renewed });
        foreach (var route in Routes(app).Where(r => r.Method == "GET" && !r.Pattern.Contains('{')))
            await KeepAsync(await (Kiosk.Contains(route.Key) ? kiosk : admin).GetAsync(route.Pattern, Ct));

        var (pages, journal, data) = (string.Join('\n', seen), string.Join('\n', logs.Lines), await DumpAsync(app));
        Assert.All([TestApp.BootstrapSecret, TestApp.KioskSecret, TestApp.Password, wrong, plug, renewed], secret =>
        {
            Assert.DoesNotContain(secret, pages);
            Assert.DoesNotContain(secret, journal);
            Assert.DoesNotContain(secret, data);
            Assert.DoesNotContain(Convert.ToHexStringLower(Encoding.UTF8.GetBytes(secret)), data); // colonnes binaires
        });
        // Aucune empreinte de mot de passe, même celle d'une écriture refusée.
        const string hash = "AQAAAA[A-Za-z0-9+/=]{40,}";
        Assert.Matches(hash, data);
        Assert.DoesNotMatch(hash, pages + journal);
    }

    [Fact]
    public async Task Sensitive_operations_and_refusals_are_audited()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var admin = app.Browser();
        var kiosk = app.Browser();
        const string renewed = "nouveau mot de passe solide";
        Task<HttpResponseMessage> PasswordAsync(string current) => admin.PostFormAsync("/profile/password",
            new() { ["CurrentPassword"] = current, ["NewPassword"] = renewed, ["Confirmation"] = renewed }, tokenPage: "/profile");

        await app.InitializeAsync(admin, secret: "faux");
        await app.InitializeAsync(admin);
        await kiosk.PostFormAsync("/kiosk/activate", new() { ["KioskSecret"] = "faux" });
        await kiosk.PostFormAsync("/kiosk/activate", new() { ["KioskSecret"] = TestApp.KioskSecret });
        await TestApp.LoginAsync(admin, "faux");
        await TestApp.LoginAsync(admin);
        for (var i = 0; i < LoginGuard.MaxFailures; i++)
            await PasswordAsync("faux");
        await PasswordAsync(TestApp.Password); // compte verrouillé
        await using (var db = app.Db())
            await db.AdminAccounts.ExecuteUpdateAsync(u => u.SetProperty(a => a.LockoutUntil, (DateTimeOffset?)null), Ct);
        var service = await InventoryTests.ServiceAsync(admin, "Gitea");
        await InventoryTests.AddProbeAsync(admin, service, "HTTP", "https://192.0.2.60/");
        await admin.PostFormAsync("/settings/theme", new() { ["theme"] = "Dark" }, tokenPage: "/settings");
        await admin.PostFormAsync($"/services/{service}/interventions",
            new() { ["action"] = "Stop", ["key"] = Guid.NewGuid().ToString() }, tokenPage: "/settings");
        await PasswordAsync(TestApp.Password);
        await TestApp.LoginAsync(admin, renewed);
        await admin.PostFormAsync("/auth/logout", [], tokenPage: "/profile");

        await using var check = app.Db();
        var events = await check.AuditEvents.AsNoTracking().OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).ToListAsync(Ct);
        Assert.Equal(
        [
            "Anonymous setup.create Denied", "Anonymous setup.create Success",
            "Anonymous kiosk.activate Denied", "Anonymous kiosk.activate Success",
            "Anonymous auth.login Failure", "Admin auth.login Success",
            .. Enumerable.Repeat("Admin account.password Failure", LoginGuard.MaxFailures - 1), "Admin auth.lockout Denied",
            "Admin account.password Denied",
            "Admin service.create Success", "Admin probe.create Success", "Admin settings.theme Success",
            "Admin docker.intervention Denied", "Admin account.password Success", "Admin auth.login Success", "Admin auth.logout Success",
        ], events.Select(e => $"{e.ActorType} {e.Action} {e.Outcome}"));
        Assert.All(events, e => Assert.NotEmpty(e.CorrelationId!));
    }

    // Code source (REQ-SEC02) ; seul HTML construit hors des vues : les SVG de Ui.cs, faits de nombres et de tracés constants.

    [Theory]
    [InlineData("*.cs", @"Html\.Raw|new HtmlString(?!\(svg\.Append|\(\s*\$""""""<svg )|IgnoreAntiforgeryToken|(FromSqlRaw|ExecuteSqlRaw(Async)?|SqlQueryRaw)(<\w+>)?\(\s*\$|Process\.Start|EnableSensitiveDataLogging")]
    [InlineData("*.cshtml", @"Html\.Raw|<script(?![^>]*\ssrc=)|<style|\s(style|on[a-z]+)=""|javascript:")]
    [InlineData("*.js", @"innerHTML|outerHTML|insertAdjacentHTML|document\.write|\beval\(|new Function")]
    public void The_source_code_keeps_away_from_dangerous_constructs(string files, string forbidden)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "HomeOps.slnx")))
            root = root.Parent!;
        var sources = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), files, SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")).ToList();

        Assert.NotEmpty(sources);
        Assert.DoesNotContain(sources, f => Regex.IsMatch(File.ReadAllText(f), forbidden));
    }
}
