using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HomeOps.Data;
using HomeOps.Data.Energy;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>
/// ENE-02 et CON-01 : carte énergie de la vue d'ensemble, détail 24 h, 7 j et 30 j, API ; trous et parts estimées affichés,
/// coût au tarif actuel ou « tarif non renseigné », données simulées signalées et jamais additionnées aux réelles (REQ-E09,
/// REQ-U07), mesure périmée ou collecte désactivée, absence de configuration.
/// </summary>
public sealed partial class EnergyViewTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Plug = "shellypmminig3-84fce63957f0", OldPlug = "shellypmminig3-000000000001";
    private static readonly TimeSpan Step = TimeSpan.FromMinutes(2);

    /// <summary>Heure de Paris en décembre (UTC+1), en UTC comme timestamptz l'exige.</summary>
    private static DateTimeOffset At(int day, int hour, int minute) =>
        new DateTimeOffset(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(1)).ToUniversalTime();

    private static readonly DateTimeOffset Now = At(3, 12, 0);

    private async Task<(TestApp App, HttpClient Admin)> AdminAsync()
    {
        var app = await TestApp.CreateAsync(pg, clock: new TestClock(Now));
        var admin = app.Browser();
        await app.InitializeAsync(admin);
        await TestApp.LoginAsync(admin);
        return (app, admin);
    }

    private static async Task<Guid> SourceAsync(TestApp app, string identity = Plug, EnergySourceKind kind = EnergySourceKind.Real,
        bool enabled = true, decimal? tariff = 0.25m, DateTimeOffset? configuredAt = null)
    {
        await using var db = app.Db();
        var source = new EnergySource
        {
            Id = Guid.CreateVersion7(), DeviceIdentity = identity, Kind = kind, Enabled = enabled, Address = "192.0.2.50",
            ConfiguredAt = configuredAt ?? At(1, 8, 0), TariffEurPerKwh = tariff, MaxPowerW = 3680,
        };
        db.EnergySources.Add(source);
        await db.SaveChangesAsync(Ct);
        return source.Id;
    }

    /// <summary>
    /// Relevés valides toutes les 2 min (collecte continue) sur chaque segment, à puissance constante ; entre deux segments,
    /// un intervalle non continu porte l'énergie du trou, comme l'ingestion (Readings).
    /// </summary>
    private static async Task SeedAsync(TestApp app, Guid sourceId, decimal powerW, params (DateTimeOffset From, DateTimeOffset To)[] segments)
    {
        await using var db = app.Db();
        var epoch = new EnergyEpoch { Id = Guid.CreateVersion7(), SourceId = sourceId, StartedAt = segments[0].From, Reason = EpochReason.FirstReference };
        db.EnergyEpochs.Add(epoch);
        EnergyReading? previous = null;
        foreach (var (from, to) in segments)
            for (var at = from; at <= to; at += Step)
            {
                var total = previous is null ? 1000 : previous.TotalWh!.Value + powerW * (decimal)(at - previous.ObservedAt).TotalHours;
                var reading = new EnergyReading
                {
                    Id = Guid.CreateVersion7(), SourceId = sourceId, EpochId = epoch.Id, ObservedAt = at, PowerW = powerW, TotalWh = total,
                    Quality = ReadingQuality.Valid,
                };
                db.EnergyReadings.Add(reading);
                if (previous is not null)
                    db.EnergyIntervals.Add(new EnergyInterval
                    {
                        Id = Guid.CreateVersion7(), SourceId = sourceId, EpochId = epoch.Id, StartReadingId = previous.Id, EndReadingId = reading.Id,
                        StartAt = previous.ObservedAt, EndAt = at, DeltaWh = total - previous.TotalWh!.Value, Quality = IntervalQuality.Valid,
                        IsContinuous = at - previous.ObservedAt <= Readings.Continuity,
                    });
                previous = reading;
            }
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Texte visible de la page : balises retirées, espaces réduits.</summary>
    private static async Task<string> TextAsync(HttpClient admin, string path)
    {
        var response = await admin.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Spaces().Replace(Tags().Replace(await response.TextAsync(), " "), " ");
    }

    private static async Task<JsonElement> ApiAsync(HttpClient admin, string query)
    {
        var response = await admin.GetAsync("/api/energy" + query, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
    }

    [Fact]
    public async Task Without_a_source_the_card_and_the_detail_lead_to_the_settings()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;

        var home = await (await admin.GetAsync("/", Ct)).TextAsync();
        var detail = await (await admin.GetAsync("/energy", Ct)).TextAsync();

        Assert.Contains("Prise non configurée : associez une prise Shelly pour suivre la consommation.", home);
        Assert.Contains("href=\"/settings#titre-energie\"", home);
        Assert.DoesNotContain("href=\"/energy\"", home);
        Assert.Contains("Suivi énergétique non configuré", detail);
        Assert.Contains("href=\"/settings#titre-energie\"", detail);
        Assert.Equal(JsonValueKind.Null, (await ApiAsync(admin, "")).GetProperty("source").ValueKind);
    }

    [Fact]
    public async Task The_card_shows_current_power_today_and_its_estimated_cost()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        var source = await SourceAsync(app);
        await SeedAsync(app, source, 120, (At(3, 10, 0), At(3, 11, 0)), (At(3, 11, 10), At(3, 12, 0)));

        var home = await TextAsync(admin, "/");

        Assert.Contains("Puissance actuelle 120 W", home);
        Assert.Contains("Aujourd’hui 0,24 kWh, partiel", home);
        Assert.Contains("Coût estimé ≈ 0,06 € au tarif actuel, hors abonnement", home);
        Assert.Contains("Dernier relevé à l'instant", home);
        Assert.Contains("href=\"/energy\"", await (await admin.GetAsync("/", Ct)).TextAsync());
        Assert.DoesNotContain("Données simulées", home);
        Assert.DoesNotContain("Mesure périmée", home);
    }

    [Fact]
    public async Task The_last_24_hours_show_the_power_curve_with_its_gaps_never_at_zero()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        var source = await SourceAsync(app);
        await SeedAsync(app, source, 120, (At(3, 10, 0), At(3, 11, 0)), (At(3, 11, 10), At(3, 12, 0)));

        var page = await TextAsync(admin, "/energy");
        var html = await (await admin.GetAsync("/energy?period=24h", Ct)).TextAsync();

        Assert.Contains($"{Plug} · prise réelle · activée", page);
        Assert.Contains("Énergie mesurée, partielle 0,24 kWh 24 dernières heures", page);
        Assert.Contains("Coût estimé ≈ 0,06 € au tarif actuel de 0,25 €/kWh, hors abonnement", page);
        Assert.Contains("Puissance actuelle 120 W dernier relevé à l'instant", page);
        Assert.Contains("Pic 120 W moyenne sur 5 min, de 10:00 à 10:05", page);
        Assert.Contains("Puissance relevée sur 7 % des 24 dernières heures.", page);
        Assert.Contains("Pas de relevé du 02/12 12:00 au 03/12 10:00", page);
        Assert.Contains("Pas de relevé de 11:00 à 11:10", page);
        Assert.Contains("aria-current=\"page\" href=\"/energy?period=24h\"", html);
        Assert.Matches("<svg [^>]*role=\"img\" aria-label=\"Puissance moyenne par tranche de 5 min sur les 24 dernières heures, de 0 à 200 W : pic 120 W, 2 périodes sans relevé.\"", html);
        Assert.Equal(2, ChartGaps().Count(html));
        Assert.DoesNotContain("répartis par estimation", page);
    }

    [Fact]
    public async Task Days_show_daily_energy_partial_days_and_estimated_parts_at_midnight()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        var source = await SourceAsync(app);
        await SeedAsync(app, source, 120, (At(1, 23, 57), At(3, 12, 0)));

        var page = await TextAsync(admin, "/energy?period=7d");
        var html = await (await admin.GetAsync("/energy?period=7d", Ct)).TextAsync();

        Assert.Contains("Énergie mesurée, partielle 4,324 kWh 7 derniers jours", page);
        Assert.Contains("Coût estimé ≈ 1,08 € au tarif actuel de 0,25 €/kWh, hors abonnement", page);
        Assert.Contains("Jour le plus élevé 2,88 kWh mer. 02/12", page);
        Assert.Contains("2 jours sur 7 sans trou de collecte, jour en cours compris.", page);
        Assert.Contains("ven. 27/11 — pas de relevé", page);
        Assert.Contains("mar. 01/12 0,006 kWh partiel, dont 0,002 kWh estimés", page);
        Assert.Contains("mer. 02/12 2,88 kWh complet, dont 0,004 kWh estimés", page);
        Assert.Contains("jeu. 03/12 1,438 kWh en cours, dont 0,002 kWh estimés", page);
        Assert.Matches("aria-label=\"Consommation par jour sur les 7 derniers jours, de 0 à 5 kWh : jour le plus élevé 2,88 kWh, 4 jours sans relevé.\"", html);
        Assert.Equal(4, ChartGaps().Count(html));
        Assert.Contains("aria-current=\"page\" href=\"/energy?period=7d\"", html);

        var month = await TextAsync(admin, "/energy?period=30d");
        Assert.Contains("Énergie mesurée, partielle 4,324 kWh 30 derniers jours", month);
        Assert.Contains("2 jours sur 30 sans trou de collecte, jour en cours compris.", month);
    }

    [Fact]
    public async Task A_simulated_source_is_badged_and_never_added_to_a_real_one_whose_cost_follows_the_current_tariff()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        var old = await SourceAsync(app, OldPlug, enabled: false, tariff: 0.25m, configuredAt: At(2, 8, 0));
        await SeedAsync(app, old, 120, (At(1, 10, 0), At(1, 11, 0)));
        var simulated = await SourceAsync(app, kind: EnergySourceKind.Simulated, tariff: 0.3m, configuredAt: At(2, 9, 0));
        await SeedAsync(app, simulated, 60, (At(3, 11, 0), At(3, 12, 0)));

        var home = await TextAsync(admin, "/");
        var week = await TextAsync(admin, "/energy?period=7d");
        var html = await (await admin.GetAsync("/energy?period=7d", Ct)).TextAsync();
        var history = await TextAsync(admin, $"/energy?period=7d&source={old}");

        Assert.Contains("Données simulées", home);
        Assert.Contains("Données simulées", week);
        Assert.Contains($"{Plug} · simulateur du lab · activée", week);
        Assert.Contains("Énergie mesurée, partielle 0,06 kWh 7 derniers jours", week);
        Assert.Contains($"Autres sources {OldPlug} · prise réelle · désactivée", week);
        Assert.Contains($"href=\"/energy?period=7d&source={old}\"", html);
        Assert.Contains($"{OldPlug} · prise réelle · désactivée", history);
        Assert.DoesNotContain("Données simulées", history);
        Assert.Contains("Énergie mesurée, partielle 0,12 kWh 7 derniers jours", history);
        Assert.Contains("Coût estimé ≈ 0,04 € au tarif actuel de 0,3 €/kWh, hors abonnement", history);
        Assert.Contains("Collecte désactivée", history);
        Assert.Contains($"aria-current=\"page\" href=\"/energy?period=24h&source={old}\"",
            await (await admin.GetAsync($"/energy?source={old}", Ct)).TextAsync());

        var api = await ApiAsync(admin, "?period=7d");
        Assert.True(api.GetProperty("source").GetProperty("simulated").GetBoolean());
        Assert.Equal("SIMULATED", api.GetProperty("source").GetProperty("kind").GetString());
        Assert.Equal(0.06m, api.GetProperty("energy").GetProperty("kwh").GetDecimal());
        Assert.False((await ApiAsync(admin, $"?period=7d&sourceId={old}")).GetProperty("source").GetProperty("simulated").GetBoolean());
    }

    [Fact]
    public async Task A_stale_measure_keeps_its_date_and_a_disabled_source_keeps_its_history()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        var source = await SourceAsync(app);
        await SeedAsync(app, source, 120, (At(3, 10, 0), At(3, 11, 50)));
        await using (var db = app.Db())
        {
            db.EnergyReadings.Add(new EnergyReading
            {
                Id = Guid.CreateVersion7(), SourceId = source, ObservedAt = At(3, 11, 52), Quality = ReadingQuality.Error, ErrorCode = "TIMEOUT",
            });
            await db.SaveChangesAsync(Ct);
        }

        var home = await TextAsync(admin, "/");
        var detail = await TextAsync(admin, "/energy");

        Assert.Contains("Mesure périmée", home);
        Assert.Contains("Puissance actuelle —", home);
        Assert.Contains("Dernière valeur : 120 W le 03/12/2026 11:50 ; dernier relevé en échec : délai dépassé", home);
        Assert.Contains("Puissance actuelle — dernière valeur : 120 W le 03/12/2026 11:50", detail);
        Assert.Contains("Mesure périmée", detail);

        await using (var db = app.Db())
            await db.EnergySources.Where(s => s.Id == source).ExecuteUpdateAsync(u => u.SetProperty(s => s.Enabled, false), Ct);

        home = await TextAsync(admin, "/");
        detail = await TextAsync(admin, "/energy");
        Assert.Contains("Collecte désactivée", home);
        Assert.Contains("Réactiver dans les réglages", home);
        Assert.DoesNotContain("Mesure périmée", home);
        Assert.Contains("Collecte désactivée", detail);
        Assert.Contains("0,22 kWh", detail);
    }

    [Fact]
    public async Task Without_a_tariff_no_cost_is_estimated()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        var source = await SourceAsync(app, tariff: null);
        await SeedAsync(app, source, 120, (At(3, 11, 0), At(3, 12, 0)));

        Assert.Contains("Coût estimé tarif non renseigné", await TextAsync(admin, "/"));
        Assert.Contains("Coût estimé — tarif non renseigné", await TextAsync(admin, "/energy"));
        var api = await ApiAsync(admin, "");
        Assert.Equal(JsonValueKind.Null, api.GetProperty("tariffEurPerKwh").ValueKind);
        Assert.Equal(JsonValueKind.Null, api.GetProperty("energy").GetProperty("costEur").ValueKind);
    }

    [Fact]
    public async Task An_empty_period_says_no_data_with_the_retention_instead_of_a_flat_curve()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        await SourceAsync(app);

        var page = await TextAsync(admin, "/energy");

        Assert.Contains("Aucune donnée sur cette période : l’historique est conservé 30 jours.", page);
        Assert.Contains("Puissance actuelle — aucun relevé", page);
        Assert.DoesNotContain("role=\"img\"", await (await admin.GetAsync("/energy", Ct)).TextAsync());
        Assert.Contains("Aucun relevé pour l’instant", await TextAsync(admin, "/"));
    }

    [Fact]
    public async Task The_api_returns_bounded_series_and_refuses_unknown_periods_sources_and_other_principals()
    {
        var (app, admin) = await AdminAsync();
        await using var _ = app;
        var source = await SourceAsync(app);
        await SeedAsync(app, source, 120, (At(3, 10, 0), At(3, 11, 0)), (At(3, 11, 10), At(3, 12, 0)));

        var day = await ApiAsync(admin, "");
        var points = day.GetProperty("power").GetProperty("points");
        Assert.Equal("24h", day.GetProperty("period").GetString());
        Assert.Equal(288, points.GetArrayLength());
        Assert.InRange(points.GetArrayLength(), 1, 300);
        Assert.Equal(JsonValueKind.Null, points[0].GetProperty("powerW").ValueKind);
        Assert.Equal(120m, points[points.GetArrayLength() - 1].GetProperty("powerW").GetDecimal());
        Assert.Equal(0.24m, day.GetProperty("energy").GetProperty("kwh").GetDecimal());
        Assert.False(day.GetProperty("energy").GetProperty("complete").GetBoolean());
        Assert.Equal(0.06m, day.GetProperty("energy").GetProperty("costEur").GetDecimal());
        Assert.Equal(0.25m, day.GetProperty("tariffEurPerKwh").GetDecimal());
        Assert.Equal(120m, day.GetProperty("now").GetProperty("powerW").GetDecimal());
        Assert.False(day.GetProperty("now").GetProperty("stale").GetBoolean());
        Assert.Equal(JsonValueKind.Null, day.GetProperty("days").ValueKind);
        Assert.DoesNotContain("192.0.2.50", day.GetRawText());

        var week = await ApiAsync(admin, "?period=7d");
        Assert.Equal(7, week.GetProperty("days").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, week.GetProperty("power").ValueKind);
        Assert.Equal("2026-12-03", week.GetProperty("days")[6].GetProperty("date").GetString());
        Assert.True(week.GetProperty("days")[6].GetProperty("inProgress").GetBoolean());
        Assert.Equal(30, (await ApiAsync(admin, "?period=30d")).GetProperty("days").GetArrayLength());

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/energy?period=1y", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/energy?sourceId={Guid.NewGuid()}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/energy?source={Guid.NewGuid()}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Browser().GetAsync("/api/energy", Ct)).StatusCode);
        Assert.StartsWith("/auth/login", (await app.Browser().GetAsync("/energy", Ct)).Location());

        var kiosk = app.Browser();
        await kiosk.PostFormAsync("/kiosk/activate", new() { ["KioskSecret"] = TestApp.KioskSecret });
        Assert.Equal(HttpStatusCode.Unauthorized, (await kiosk.GetAsync("/api/energy", Ct)).StatusCode);
        Assert.StartsWith("/auth/login", (await kiosk.GetAsync("/energy", Ct)).Location());
    }

    [Fact]
    public void Scales_round_up_to_readable_values()
    {
        Assert.Equal(200m, Charts.Scale(120m, 50m));
        Assert.Equal(50m, Charts.Scale(0m, 50m));
        Assert.Equal(5m, Charts.Scale(2.88m, 0.1m));
        Assert.Equal(0.25m, Charts.Scale(0.24m, 0.1m));
        Assert.Equal(1000m, Charts.Scale(1000m, 50m));
        Assert.Equal(2500m, Charts.Scale(2001m, 50m));
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex("class=\"chart-gap\"")]
    private static partial Regex ChartGaps();
}
