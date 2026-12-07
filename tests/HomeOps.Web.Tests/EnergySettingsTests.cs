using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HomeOps.Data;
using HomeOps.Data.Energy;
using HomeOps.Data.Tests;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HomeOps.Web.Tests;

/// <summary>
/// ENE-01, REC21 (Web) et REQ-E10 : tester puis enregistrer la prise, mot de passe en écriture seule, autre prise et nouvel
/// historique, désactivation, saisies refusées, worker absent ou muet, mode simulé, aucune route de commande de la prise.
/// </summary>
public sealed class EnergySettingsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Plug = "shellypmminig3-84fce63957f0", OtherPlug = "shellypmminig3-000000000001", Secret = "mot-de-passe-prise";
    private const string Address = "192.0.2.50", OtherAddress = "192.0.2.51";

    private async Task<(TestApp App, HttpClient Admin)> AdminAsync(bool simulated = false)
    {
        var app = await TestApp.CreateAsync(pg, configure: simulated ? b => b.UseSetting("HomeOps:Environment", "lab").UseSetting("HomeOps:Energy:Simulated", "true") : null);
        var admin = app.Browser();
        await app.InitializeAsync(admin);
        await TestApp.LoginAsync(admin);
        return (app, admin);
    }

    /// <summary>Prises du réseau simulé : la prise attendue demande le mot de passe, une autre répond à OtherAddress.</summary>
    private static FakePlugWorker.Reply? Network(string address, string? password) => address switch
    {
        Address => password == Secret ? new(Plug) : new(null, password is null ? EnergyErrors.AuthRequired : EnergyErrors.AuthFailed),
        OtherAddress => new(OtherPlug),
        _ => new(null, "TIMEOUT"),
    };

    private static Dictionary<string, string> Form(long revision, bool enabled = true, string address = Address, string password = Secret,
        string tariff = "0,2516", string maxPower = "3680", bool removePassword = false) => new()
    {
        ["Energy.Revision"] = revision.ToString(), ["Energy.Enabled"] = enabled ? "true" : "false", ["Energy.Address"] = address,
        ["Energy.Password"] = password, ["Energy.Tariff"] = tariff, ["Energy.MaxPowerW"] = maxPower,
        ["Energy.RemovePassword"] = removePassword ? "true" : "false",
    };

    private static Task<HttpResponseMessage> PostAsync(HttpClient admin, string path, Dictionary<string, string> form) =>
        admin.PostFormAsync(path, form, tokenPage: "/settings");

    private static async Task<long> RevisionAsync(TestApp app)
    {
        await using var db = app.Db();
        return (await db.LatestAsync(Ct)).Revision();
    }

    private static string? Reveal(TestApp app, byte[]? credential) => credential is null ? null : Encoding.UTF8.GetString(
        app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(EnergySettings.CredentialPurpose).Unprotect(credential));

    [Fact]
    public async Task A_plug_is_tested_then_saved_and_its_password_is_never_shown_again()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        await using var worker = await FakePlugWorker.StartAsync(app, Network);
        await using var db = app.Db();
        Assert.Contains("aucune : suivi non configuré", await (await admin.GetAsync("/settings", Ct)).TextAsync());

        var tested = await PostAsync(admin, "/settings/energy/test", Form(0));

        Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        var page = await tested.TextAsync();
        Assert.Contains($"Prise jointe : « {Plug} », 12,5 W à l'instant. Rien n'est enregistré.", page);
        Assert.DoesNotContain(Secret, page);
        Assert.False(await db.EnergySources.AnyAsync(Ct));

        var saved = await PostAsync(admin, "/settings/energy", Form(0));

        Assert.Equal("/settings?notice=energy-created", saved.Location());
        var source = await db.EnergySources.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((Plug, EnergySourceKind.Real, true, Address, 0.2516m, 3680m),
            (source.DeviceIdentity, source.Kind, source.Enabled, source.Address, source.TariffEurPerKwh, source.MaxPowerW));
        Assert.Equal(Secret, Reveal(app, source.CredentialProtected));
        var shown = await (await admin.GetAsync(saved.Location(), Ct)).TextAsync();
        Assert.Contains("Prise enregistrée : son historique démarre ici", shown);
        Assert.Contains("enregistré, jamais réaffiché", shown);
        Assert.Contains("0,2516 €/kWh, hors abonnement", shown);
        Assert.Contains("<dt>Dernier relevé</dt>", shown);
        Assert.DoesNotContain(Secret, shown);
        Assert.False(await db.EnergyReadings.AnyAsync(Ct)); // le test n'entre pas dans l'historique
        Assert.True(await db.EnergyChecks.AllAsync(c => c.CredentialProtected == null, Ct));
        Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "settings.energy" && e.TargetId == source.Id, Ct));
    }

    [Fact]
    public async Task The_saved_password_is_kept_or_removed_and_a_stale_form_never_overwrites()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        await using var worker = await FakePlugWorker.StartAsync(app, Network);
        await using var db = app.Db();
        await PostAsync(admin, "/settings/energy", Form(0));
        var first = await RevisionAsync(app);

        var kept = await PostAsync(admin, "/settings/energy", Form(first, password: "", tariff: "0.30"));

        Assert.Equal("/settings?notice=energy-saved", kept.Location());
        var source = await db.EnergySources.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((0.30m, Secret), (source.TariffEurPerKwh, Reveal(app, source.CredentialProtected)));

        var removed = await PostAsync(admin, "/settings/energy", Form(await RevisionAsync(app), password: "", removePassword: true));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, removed.StatusCode);
        Assert.Contains("La prise n'a pas pu être lue : la prise demande un mot de passe. Rien n'est enregistré.", await removed.TextAsync());

        var stale = await PostAsync(admin, "/settings/energy", Form(first, tariff: "0.10"));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("La configuration énergétique a été modifiée entre-temps", await stale.TextAsync());
        source = await db.EnergySources.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((0.30m, Secret), (source.TariffEurPerKwh, Reveal(app, source.CredentialProtected)));
    }

    [Fact]
    public async Task Another_plug_opens_a_new_source_and_disabling_keeps_the_history()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        await using var worker = await FakePlugWorker.StartAsync(app, Network);
        await using var db = app.Db();
        await PostAsync(admin, "/settings/energy", Form(0));

        var tested = await PostAsync(admin, "/settings/energy/test", Form(await RevisionAsync(app), address: OtherAddress));
        Assert.Contains("C'est une autre prise que celle enregistrée : l'enregistrer ouvrira un nouvel historique.", await tested.TextAsync());
        Assert.Equal("/settings?notice=energy-created", (await PostAsync(admin, "/settings/energy", Form(await RevisionAsync(app), address: OtherAddress))).Location());

        var checks = await db.EnergyChecks.CountAsync(Ct);
        var disabled = await PostAsync(admin, "/settings/energy", Form(await RevisionAsync(app), enabled: false, address: "", maxPower: ""));

        Assert.Equal("/settings?notice=energy-disabled", disabled.Location());
        Assert.Equal(checks, await db.EnergyChecks.CountAsync(Ct)); // désactiver n'interroge pas la prise
        var sources = await db.EnergySources.AsNoTracking().OrderBy(s => s.Id).ToListAsync(Ct);
        // Désactiver applique le formulaire : l'adresse vidée est retirée.
        Assert.Equal([(Plug, false, Address), (OtherPlug, false, (string?)null)], sources.Select(s => (s.DeviceIdentity, s.Enabled, s.Address)));
        var page = await (await admin.GetAsync(disabled.Location(), Ct)).TextAsync();
        Assert.Contains("Suivi énergétique désactivé : plus aucune lecture, l'historique est conservé.", page);
        Assert.Contains($"{OtherPlug} · désactivée", page);
    }

    [Fact]
    public async Task A_tested_password_is_typed_again_to_save()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        await using var worker = await FakePlugWorker.StartAsync(app, Network);
        await using var db = app.Db();

        var tested = await PostAsync(admin, "/settings/energy/test", Form(0));
        Assert.Contains("Rien n'est enregistré. Ressaisissez le mot de passe pour enregistrer : il n'est jamais réaffiché.", await tested.TextAsync());

        // Le formulaire renvoyé par le test n'a plus de mot de passe : l'enregistrer tel quel est refusé, rien n'est perdu en silence.
        var blank = await PostAsync(admin, "/settings/energy", Form(0, password: ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blank.StatusCode);
        Assert.Contains("la prise demande un mot de passe. Rien n'est enregistré.", await blank.TextAsync());
        Assert.False(await db.EnergySources.AnyAsync(Ct));

        Assert.Equal("/settings?notice=energy-created", (await PostAsync(admin, "/settings/energy", Form(0))).Location());
        Assert.Equal(Secret, Reveal(app, (await db.EnergySources.AsNoTracking().SingleAsync(Ct)).CredentialProtected));
    }

    [Fact]
    public async Task The_password_is_removed_and_a_new_address_never_receives_the_saved_one()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        var seen = new System.Collections.Concurrent.ConcurrentQueue<(string Address, string? Password)>();
        await using var worker = await FakePlugWorker.StartAsync(app, (a, p) =>
        {
            seen.Enqueue((a, p));
            return a == Address && p is Secret or null ? new(Plug) : Network(a, p);
        });
        await using var db = app.Db();
        await PostAsync(admin, "/settings/energy", Form(0));

        var moved = await PostAsync(admin, "/settings/energy/test", Form(await RevisionAsync(app), address: OtherAddress, password: ""));
        Assert.Equal(HttpStatusCode.BadRequest, moved.StatusCode);
        var page = await moved.TextAsync();
        Assert.Contains("Nouvelle adresse : ressaisissez le mot de passe de la prise, ou retirez-le. L'ancien n'est jamais envoyé à une autre adresse.", page);
        Assert.Matches("id=\"Energy.Password\"[^>]*aria-invalid=\"true\"", page);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(admin, "/settings/energy", Form(await RevisionAsync(app), address: OtherAddress, password: ""))).StatusCode);
        Assert.DoesNotContain(seen, s => s.Address == OtherAddress);

        var removed = await PostAsync(admin, "/settings/energy", Form(await RevisionAsync(app), password: "", removePassword: true));

        Assert.Equal("/settings?notice=energy-saved", removed.Location());
        Assert.Equal((Address, (string?)null), seen.Last());
        var source = await db.EnergySources.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((true, (byte[]?)null), (source.Enabled, source.CredentialProtected));
        Assert.Contains("<dt>Mot de passe</dt><dd>aucun</dd>", await (await admin.GetAsync(removed.Location(), Ct)).TextAsync());
    }

    [Fact]
    public async Task Returning_to_a_previous_plug_shows_it_and_keeps_it_active()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        await using var worker = await FakePlugWorker.StartAsync(app, Network);
        await using var db = app.Db();
        await PostAsync(admin, "/settings/energy", Form(0));
        await PostAsync(admin, "/settings/energy", Form(await RevisionAsync(app), address: OtherAddress));

        var back = await PostAsync(admin, "/settings/energy", Form(await RevisionAsync(app)));

        Assert.Equal("/settings?notice=energy-saved", back.Location()); // l'historique de la première prise reprend
        var page = await (await admin.GetAsync(back.Location(), Ct)).TextAsync();
        Assert.Contains($"{Plug} · activée", page);
        Assert.Contains($"value=\"{Address}\"", page);
        var checks = await db.EnergyChecks.CountAsync(Ct);
        Assert.Equal("/settings?notice=energy-saved", (await PostAsync(admin, "/settings/energy", Form(await RevisionAsync(app), password: "", tariff: "0,30"))).Location());
        Assert.Equal(checks, await db.EnergyChecks.CountAsync(Ct));
        var sources = await db.EnergySources.AsNoTracking().OrderBy(s => s.Id).ToListAsync(Ct);
        Assert.Equal([(Plug, true, (decimal?)0.30m), (OtherPlug, false, 0.2516m)], sources.Select(s => (s.DeviceIdentity, s.Enabled, s.TariffEurPerKwh)));
    }

    [Fact]
    public async Task Tariff_and_power_change_without_a_test_and_disabling_applies_the_form()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        var online = true;
        await using var worker = await FakePlugWorker.StartAsync(app, (a, p) => online ? Network(a, p) : new(null, "TIMEOUT"));
        await using var db = app.Db();
        await PostAsync(admin, "/settings/energy", Form(0));
        var checks = await db.EnergyChecks.CountAsync(Ct);
        online = false;

        var changed = await PostAsync(admin, "/settings/energy", Form(await RevisionAsync(app), password: "", tariff: "0,30", maxPower: "2300"));

        Assert.Equal("/settings?notice=energy-saved", changed.Location()); // prise hors ligne : tarif et puissance ne la testent pas
        var source = await db.EnergySources.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((0.30m, 2300m, Secret), (source.TariffEurPerKwh, source.MaxPowerW, Reveal(app, source.CredentialProtected)));

        var disabled = await PostAsync(admin, "/settings/energy", Form(await RevisionAsync(app), enabled: false, password: "", tariff: "0,28",
            removePassword: true));

        Assert.Equal("/settings?notice=energy-disabled", disabled.Location());
        Assert.Equal(checks, await db.EnergyChecks.CountAsync(Ct));
        source = await db.EnergySources.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((false, Address, (byte[]?)null, 0.28m, 3680m),
            (source.Enabled, source.Address, source.CredentialProtected, source.TariffEurPerKwh, source.MaxPowerW));
    }

    private const string AddressError = "Indiquez le nom ou l'adresse IP de la prise sur le réseau local, sans http:// ni port.",
        PowerError = "Indiquez la puissance maximale du matériel, de 1 à 10 000 W", TariffError = "Le tarif est compris entre 0 et 10 €/kWh, avec 4 décimales au plus.";

    [Theory]
    [InlineData("http://192.0.2.50", "3680", "0,25", "Energy.Address", AddressError)]
    [InlineData("192.0.2.50:80", "3680", "0,25", "Energy.Address", AddressError)]
    [InlineData(Address, "", "0,25", "Energy.MaxPowerW", PowerError)]
    [InlineData(Address, "10001", "0,25", "Energy.MaxPowerW", PowerError)]
    [InlineData(Address, "3680", "0,12345", "Energy.Tariff", TariffError)]
    [InlineData(Address, "3680", "-1", "Energy.Tariff", TariffError)]
    public async Task Invalid_input_is_refused_before_any_test(string address, string maxPower, string tariff, string field, string message)
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        await using var worker = await FakePlugWorker.StartAsync(app, Network);

        var refused = await PostAsync(admin, "/settings/energy", Form(0, address: address, maxPower: maxPower, tariff: tariff));

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var page = await refused.TextAsync();
        Assert.Contains(message, page);
        Assert.Matches($"id=\"{Regex.Escape(field)}\"[^>]*aria-invalid=\"true\"", page);
        Assert.DoesNotContain(Secret, page);
        await using var db = app.Db();
        Assert.False(await db.EnergyChecks.AnyAsync(Ct));
        Assert.False(await db.EnergySources.AnyAsync(Ct));
    }

    [Fact]
    public async Task Without_a_worker_or_its_answer_nothing_is_saved()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        await using var db = app.Db();

        var asleep = await PostAsync(admin, "/settings/energy", Form(0));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, asleep.StatusCode);
        Assert.Contains("Test impossible : le worker ne répond pas.", await asleep.TextAsync());
        Assert.False(await db.EnergyChecks.AnyAsync(Ct));

        await using (await FakePlugWorker.StartAsync(app, (_, _) => null))
        {
            var started = TimeProvider.System.GetTimestamp();
            var silent = await PostAsync(admin, "/settings/energy/test", Form(0));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, silent.StatusCode);
            Assert.Contains("le worker n'a pas traité la demande à temps", await silent.TextAsync());
            Assert.InRange(TimeProvider.System.GetElapsedTime(started), Sources.Wait, Sources.Wait + TimeSpan.FromSeconds(5));
        }
        var check = await db.EnergyChecks.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((EnergyCheckState.Failed, EnergyErrors.Expired, (byte[]?)null), (check.State, check.ResultCode, check.CredentialProtected));
        Assert.False(await db.EnergySources.AnyAsync(Ct));
    }

    [Fact]
    public async Task A_simulated_deployment_is_marked_and_keeps_its_sources_apart()
    {
        var (app, admin) = await AdminAsync(simulated: true);
        await using var _ = app;
        await using var worker = await FakePlugWorker.StartAsync(app, Network);
        await using var db = app.Db();
        db.EnergySources.Add(new EnergySource
        {
            Id = Guid.CreateVersion7(), DeviceIdentity = Plug, Kind = EnergySourceKind.Real, Enabled = true, ConfiguredAt = DateTimeOffset.UtcNow,
            Address = Address, MaxPowerW = 3680,
        });
        await db.SaveChangesAsync(Ct);

        var page = await (await admin.GetAsync("/settings", Ct)).TextAsync();
        Assert.Contains("<span class=\"badge badge-busy\">simulé</span>", page);
        Assert.Contains("Cette source est réelle : ce déploiement relève une source simulée.", page);

        Assert.Equal("/settings?notice=energy-created", (await PostAsync(admin, "/settings/energy", Form(await RevisionAsync(app)))).Location());
        var sources = await db.EnergySources.AsNoTracking().OrderBy(s => s.Id).ToListAsync(Ct);
        Assert.Equal([(EnergySourceKind.Real, false), (EnergySourceKind.Simulated, true)], sources.Select(s => (s.Kind, s.Enabled)));
    }

    [Fact]
    public async Task No_route_can_command_the_plug()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;

        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => $"{string.Join(",", e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])} {e.RoutePattern.RawText?.TrimStart('/')}")
            .ToList();

        // Seules écritures : les Réglages ; la consultation (L4.3, spec §12.4 et §14.1) est en lecture seule.
        Assert.Equal(["GET api/energy", "GET energy", "POST settings/energy", "POST settings/energy/test"],
            routes.Where(r => r.Contains("energy", StringComparison.OrdinalIgnoreCase)).Order());
        Assert.DoesNotContain(routes, r => r.Contains("switch", StringComparison.OrdinalIgnoreCase) || r.Contains("reset", StringComparison.OrdinalIgnoreCase)
            || r.Contains("rpc", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(admin, "/settings/energy/switch", Form(0))).StatusCode);
    }
}

/// <summary>
/// Worker simulé pour les tests de prise : heartbeat récent, mot de passe déchiffré avec les clés du Web et réponse choisie
/// par adresse, écrite comme le vrai worker (DONE avec identité et puissance, ou FAILED). Sans réponse prévue, la demande attend.
/// </summary>
internal sealed class FakePlugWorker : IAsyncDisposable
{
    public sealed record Reply(string? Identity, string? Code = null);

    private readonly CancellationTokenSource stop = new();
    private Task loop = Task.CompletedTask;

    public static async Task<FakePlugWorker> StartAsync(TestApp app, Func<string, string?, Reply?> reply)
    {
        await using (var db = app.Db())
            Assert.True(await db.TryBeatAsync(DateTimeOffset.UtcNow, TimeSpan.Zero, TestContext.Current.CancellationToken));
        var protector = app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(EnergySettings.CredentialPurpose);
        var worker = new FakePlugWorker();
        worker.loop = worker.RunAsync(app, (address, credential) =>
            reply(address, credential is null ? null : Encoding.UTF8.GetString(protector.Unprotect(credential))));
        return worker;
    }

    private async Task RunAsync(TestApp app, Func<string, byte[]?, Reply?> reply)
    {
        await using var db = app.Db();
        var ct = stop.Token;
        while (!ct.IsCancellationRequested)
        {
            foreach (var check in await db.EnergyChecks.AsNoTracking().Where(c => c.State == EnergyCheckState.Pending).ToListAsync(ct))
                if (reply(check.Address, check.CredentialProtected) is { } r)
                    await db.EnergyChecks.Where(c => c.Id == check.Id && c.State == EnergyCheckState.Pending).ExecuteUpdateAsync(u => u
                        .SetProperty(c => c.State, r.Code is null ? EnergyCheckState.Done : EnergyCheckState.Failed)
                        .SetProperty(c => c.ResultCode, r.Code)
                        .SetProperty(c => c.DeviceIdentity, r.Code is null ? r.Identity : null)
                        .SetProperty(c => c.PowerW, r.Code is null ? 12.5m : null)
                        .SetProperty(c => c.CredentialProtected, (byte[]?)null), ct);
            await Task.Delay(50, ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        try
        {
            await loop;
        }
        catch (OperationCanceledException)
        {
        }
        stop.Dispose();
    }
}
