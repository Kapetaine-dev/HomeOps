using System.Net;
using System.Text.Json;
using HomeOps.Data;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>
/// REC04 : session kiosque distincte, en lecture seule, révoquée par la rotation du secret (REQ-A08, REQ-A09) ; synthèse réduite
/// calculée côté serveur, sans notes, adresses, détails Docker ni lien d'administration (REQ-U06, REQ-U07, spec §12.1 et §14.1).
/// </summary>
public sealed class KioskTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> KioskAsync(TestApp app)
    {
        await app.InitializeAsync(app.Browser());
        return await ActivateAsync(app);
    }

    private static async Task<HttpClient> ActivateAsync(TestApp app)
    {
        var kiosk = app.Browser();
        var activated = await kiosk.PostFormAsync("/kiosk/activate", new() { ["KioskSecret"] = TestApp.KioskSecret });
        Assert.Equal("/kiosk", activated.Location());
        return kiosk;
    }

    [Fact]
    public async Task Kiosk_reads_its_minimal_view_but_never_reaches_administration()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var kiosk = await KioskAsync(app);
        await using var db = app.Db();
        var hash = await db.AdminAccounts.Select(a => a.PasswordHash).SingleAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, (await kiosk.GetAsync("/kiosk", Ct)).StatusCode);
        var snapshot = JsonDocument.Parse(await kiosk.GetStringAsync("/api/kiosk", Ct)).RootElement;
        Assert.Equal(["generatedAt", "warnings", "activeIncidents", "services", "energy"], snapshot.EnumerateObject().Select(p => p.Name));
        Assert.Empty(snapshot.GetProperty("services").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("energy").ValueKind);

        Assert.StartsWith("/auth/login", (await kiosk.GetAsync("/profile", Ct)).Location());
        Assert.Equal("/auth/login?returnUrl=%2Fsummary", (await kiosk.GetAsync("/summary", Ct)).Location());
        var forged = await kiosk.PostAsync("/profile/password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["CurrentPassword"] = TestApp.Password, ["NewPassword"] = "kiosque malveillant !!", ["Confirmation"] = "kiosque malveillant !!",
            ["__RequestVerificationToken"] = await Forms.TokenAsync(kiosk, "/kiosk/activate"),
        }), Ct);
        Assert.StartsWith("/auth/login", forged.Location());
        Assert.Equal(hash, await db.AdminAccounts.Select(a => a.PasswordHash).SingleAsync(Ct));
    }

    [Fact]
    public async Task Admin_session_does_not_open_the_kiosk()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var admin = app.Browser();
        await app.InitializeAsync(admin);
        await TestApp.LoginAsync(admin);

        Assert.Equal("/kiosk/activate", (await admin.GetAsync("/kiosk", Ct)).Location());
        Assert.Equal("/kiosk/activate", (await admin.GetAsync("/kiosk/summary", Ct)).Location());
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/kiosk", Ct)).StatusCode);
    }

    [Fact]
    public async Task Kiosk_secret_is_only_accepted_posted_and_correct()
    {
        await using var app = await TestApp.CreateAsync(pg);
        await app.InitializeAsync(app.Browser());
        var browser = app.Browser();

        await browser.GetAsync($"/kiosk/activate?KioskSecret={TestApp.KioskSecret}", Ct);
        Assert.Equal("/kiosk/activate", (await browser.GetAsync("/kiosk", Ct)).Location());

        var wrong = await browser.PostFormAsync("/kiosk/activate", new() { ["KioskSecret"] = "pas-le-bon-secret-pas-le-bon-secret" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    [Fact]
    public async Task Rotating_the_kiosk_secret_revokes_kiosk_sessions()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var kiosk = await KioskAsync(app);

        await File.WriteAllTextAsync(app.KioskSecretFile, "nouveau-secret-kiosque-0123456789abcdef-0123", Ct);

        Assert.Equal("/kiosk/activate", (await kiosk.GetAsync("/kiosk", Ct)).Location());
        Assert.Equal("/kiosk/activate", (await kiosk.GetAsync("/kiosk/summary", Ct)).Location());
        Assert.Equal(HttpStatusCode.Unauthorized, (await kiosk.GetAsync("/api/kiosk", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_kiosk_summary_shows_states_and_energy_but_no_administration_detail()
    {
        await using var app = await TestApp.CreateAsync(pg, clock: new TestClock(EnergyViewTests.Now));
        var admin = app.Browser();
        await app.InitializeAsync(admin);
        await TestApp.LoginAsync(admin);
        var created = await admin.PostFormAsync("/services", new()
        {
            ["Name"] = "Gitea", ["Address"] = "https://forge-interne.lan", ["Description"] = "Description-interne",
            ["Notes"] = "Note-de-depannage",
        }, tokenPage: "/services/new");
        var serviceId = Guid.Parse(created.Location()!.Split('/')[^1]);
        Assert.Equal(HttpStatusCode.Redirect, (await InventoryTests.AddProbeAsync(admin, serviceId, "Sonde-interne", "https://192.0.2.60/")).StatusCode);
        var container = new string('d', 64);
        await using (var db = app.Db())
        {
            var probe = await db.Probes.AsNoTracking().SingleAsync(Ct);
            db.Incidents.Add(new Incident
            {
                Id = Guid.NewGuid(), ProbeId = probe.Id, ProbeRevision = 1, TargetSnapshot = probe.Target, TypeSnapshot = probe.Type,
                Status = IncidentStatus.Open, FirstFailureAt = EnergyViewTests.Now.AddMinutes(-3), OpenedAt = EnergyViewTests.Now.AddMinutes(-1),
            });
            db.DockerAssociations.Add(new DockerAssociation
            {
                Id = Guid.NewGuid(), ServiceId = serviceId, ConnectorId = FakeWorker.Connector, ContainerId = container, Revision = 1,
                ActiveFrom = EnergyViewTests.Now.AddHours(-1), LastState = DockerState.Running, LastObservedAt = EnergyViewTests.Now,
            });
            await db.SaveChangesAsync(Ct);
        }
        var source = await EnergyViewTests.SourceAsync(app, kind: EnergySourceKind.Simulated);
        await EnergyViewTests.SeedAsync(app, source, 120, (EnergyViewTests.At(3, 11, 0), EnergyViewTests.At(3, 12, 0)));
        var kiosk = await ActivateAsync(app);

        var page = await EnergyViewTests.TextAsync(kiosk, "/kiosk");
        var fragment = await kiosk.GetAsync("/kiosk/summary", Ct);
        var api = await kiosk.GetAsync("/api/kiosk", Ct);
        var html = await fragment.TextAsync();
        var json = await api.Content.ReadAsStringAsync(Ct);

        Assert.Contains("1 service · 1 incident actif", page);
        Assert.Contains("Gitea", page);
        Assert.Contains("Données simulées", page);
        Assert.Contains("Puissance actuelle 120 W", page);
        Assert.Contains("Collecte interrompue : les états affichés peuvent être périmés.", page);
        Assert.Contains("data-refresh=\"/kiosk/summary\"", html);
        Assert.DoesNotContain("<html", html);
        Assert.Contains("<div class=\"overview-main is-orbit\">", html);
        Assert.Contains("<div class=\"bubble-in\"><span class=\"tile", html);
        Assert.Contains("<svg class=\"pulse\"", html);
        Assert.All(new[] { fragment, api }, r => Assert.Equal("no-store", r.Headers.CacheControl?.ToString()));
        foreach (var hidden in new[] { "forge-interne", "Description-interne", "Note-de-depannage", "Sonde-interne", "192.0.2.60", container,
                     "192.0.2.50", EnergyViewTests.Plug, serviceId.ToString(), source.ToString() })
        {
            Assert.DoesNotContain(hidden, page);
            Assert.DoesNotContain(hidden, html);
            Assert.DoesNotContain(hidden, json);
        }
        // La synthèse administrateur, elle, montre la sonde en incident et mène aux fiches : les absences ci-dessus sont des filtrages.
        var adminSummary = await (await admin.GetAsync("/summary", Ct)).TextAsync();
        Assert.Contains("Sonde-interne", adminSummary);
        Assert.Contains($"<a class=\"bubble-in\" href=\"/services/{serviceId}\">", adminSummary);
        Assert.DoesNotContain("href=\"/services", html);
        Assert.DoesNotContain("href=\"/energy", html);
        Assert.DoesNotContain("href=\"/settings", html);

        var snapshot = JsonDocument.Parse(json).RootElement;
        var service = Assert.Single(snapshot.GetProperty("services").EnumerateArray());
        Assert.Equal(["name", "mode", "availability", "reason", "observedAt", "certificateExpiresAt"], service.EnumerateObject().Select(p => p.Name));
        Assert.Equal(("Gitea", "NORMAL", "UNAVAILABLE", "Dernière panne confirmée, données périmées"), (service.GetProperty("name").GetString(),
            service.GetProperty("mode").GetString(), service.GetProperty("availability").GetString(), service.GetProperty("reason").GetString()));
        Assert.True(snapshot.GetProperty("warnings").GetProperty("collectionStopped").GetBoolean());
        Assert.Equal(1, snapshot.GetProperty("activeIncidents").GetInt32());
        Assert.Equal("2026-12-03T11:00:00Z", snapshot.GetProperty("generatedAt").GetString());
        var energy = snapshot.GetProperty("energy");
        Assert.Equal(["simulated", "enabled", "stale", "powerW", "observedAt", "todayKwh", "todayComplete", "tariffEurPerKwh", "costEur"],
            energy.EnumerateObject().Select(p => p.Name));
        Assert.True(energy.GetProperty("simulated").GetBoolean());
        Assert.Equal(120, energy.GetProperty("powerW").GetDecimal());
    }
}
