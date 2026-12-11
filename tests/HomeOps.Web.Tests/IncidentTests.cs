using System.Net;
using HomeOps.Data;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>REC13 et REC14 (Web) : acquittement, notes, écran Incidents, modes de surveillance et vue d'ensemble ; REC27 : fiche d'un incident ancien après la purge.</summary>
public sealed class IncidentTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(TestApp App, HttpClient Admin, Guid ServiceId, Incident Incident)> IncidentAsync(PostgresFixture pg)
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        var serviceId = await InventoryTests.ServiceAsync(admin, "Gitea");
        await InventoryTests.AddProbeAsync(admin, serviceId, "HTTP", "https://192.0.2.60/");
        await using var db = app.Db();
        var probe = await db.Probes.AsNoTracking().SingleAsync(Ct);
        var now = DateTimeOffset.UtcNow;
        var incident = new Incident
        {
            Id = Guid.NewGuid(), ProbeId = probe.Id, ProbeRevision = 1, TargetSnapshot = probe.Target, TypeSnapshot = probe.Type,
            Status = IncidentStatus.Open, FirstFailureAt = now.AddMinutes(-3), OpenedAt = now.AddMinutes(-1),
        };
        db.Incidents.Add(incident);
        await db.SaveChangesAsync(Ct);
        return (app, admin, serviceId, incident);
    }

    [Fact]
    public async Task Acknowledging_twice_records_a_single_event_and_an_ended_incident_is_refused()
    {
        var (app, admin, _, incident) = await IncidentAsync(pg);
        await using var _ = app;
        var page = $"/incidents/{incident.Id}?status=active";
        Task<HttpResponseMessage> AcknowledgeAsync() =>
            admin.PostFormAsync($"/incidents/{incident.Id}/acknowledge?status=active", [], tokenPage: page);

        Assert.EndsWith("?status=active&notice=acknowledged", (await AcknowledgeAsync()).Location());
        Assert.EndsWith("&notice=already", (await AcknowledgeAsync()).Location());
        await using var db = app.Db();
        Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "incident.acknowledge" && e.TargetId == incident.Id, Ct));
        Assert.Equal(IncidentStatus.Acknowledged, await db.Incidents.Select(i => i.Status).SingleAsync(Ct));

        await db.Incidents.ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, IncidentStatus.Resolved)
            .SetProperty(i => i.ResolvedAt, DateTimeOffset.UtcNow), Ct);
        var refused = await AcknowledgeAsync();
        Assert.EndsWith("&error=ended", refused.Location());
        Assert.Contains("terminé entre-temps", await (await admin.GetAsync(refused.Location(), Ct)).TextAsync());
    }

    [Fact]
    public async Task Notes_are_added_to_open_or_resolved_incidents_and_bounded()
    {
        var (app, admin, _, incident) = await IncidentAsync(pg);
        await using var _ = app;
        var page = $"/incidents/{incident.Id}";
        Task<HttpResponseMessage> NoteAsync(string text) =>
            admin.PostFormAsync($"/incidents/{incident.Id}/notes", new() { ["text"] = text }, tokenPage: page);

        Assert.EndsWith("?notice=noted", (await NoteAsync("Disque plein sur le NAS <b>")).Location());
        var tooLong = await NoteAsync(new string('x', 4_001));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Contains("de 1 à 4000 caractères", await tooLong.TextAsync());
        await using var db = app.Db();
        await db.Incidents.ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, IncidentStatus.Resolved)
            .SetProperty(i => i.ResolvedAt, DateTimeOffset.UtcNow), Ct);
        await NoteAsync("Purge des anciennes sauvegardes");

        var html = await (await admin.GetAsync(page, Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Equal(2, await db.IncidentNotes.CountAsync(Ct));
        Assert.Contains("Disque plein sur le NAS &lt;b&gt;", html);
        Assert.Contains("Rétabli : confirmé par la sonde", WebUtility.HtmlDecode(html));
    }

    /// <summary>REC27 : la fiche d'un incident ancien garde son résumé, sa chronologie et ses notes une fois ses résultats purgés.</summary>
    [Fact]
    public async Task An_old_incident_keeps_its_summary_once_its_results_are_purged()
    {
        var (app, admin, serviceId, incident) = await IncidentAsync(pg);
        await using var _ = app;
        await using var db = app.Db();
        var today = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero); // dates entières : relues à l'identique
        var (opened, resolved) = (today.AddDays(-40), today.AddDays(-35));
        await db.Incidents.ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, IncidentStatus.Resolved)
            .SetProperty(i => i.FirstFailureAt, opened.AddMinutes(-2)).SetProperty(i => i.OpenedAt, opened)
            .SetProperty(i => i.ResolvedAt, resolved), Ct);
        db.IncidentNotes.Add(new IncidentNote { Id = Guid.NewGuid(), IncidentId = incident.Id, CreatedAt = resolved, Text = "Volume reconstruit" });
        var results = new[] { (opened, ProbeOutcome.Fail), (resolved, ProbeOutcome.Pass) }.Select(r => new ProbeResult
        {
            Id = Guid.NewGuid(), ExecutionId = Guid.NewGuid(), ProbeId = incident.ProbeId, ProbeRevision = 1, StartedAt = r.Item1,
            ObservedAt = r.Item1, Outcome = r.Item2,
        }).ToList();
        db.ProbeResults.AddRange(results);
        await db.SaveChangesAsync(Ct);
        // Service suspendu depuis le rétablissement : son dernier résultat appliqué part avec la purge.
        await db.Services.Where(s => s.Id == serviceId).ExecuteUpdateAsync(u => u.SetProperty(s => s.Mode, ServiceMode.Suspended), Ct);
        Assert.Equal(1, await db.ProbeStates.Where(s => s.ProbeId == incident.ProbeId).ExecuteUpdateAsync(u => u
            .SetProperty(s => s.LastAppliedResultId, results[1].Id).SetProperty(s => s.HealthState, HealthState.Up), Ct));

        Assert.Equal(2, await db.PurgeAsync(DateTimeOffset.UtcNow, Ct));

        var html = WebUtility.HtmlDecode(await (await admin.GetAsync($"/incidents/{incident.Id}", Ct)).Content.ReadAsStringAsync(Ct));
        Assert.Contains($"HTTP · {incident.TargetSnapshot}", html);
        Assert.Contains($"<time datetime=\"{opened.AddMinutes(-2):O}\"", html);
        Assert.Contains($"<time datetime=\"{opened:O}\"", html);
        Assert.Contains($"<time datetime=\"{resolved:O}\"", html);
        Assert.Contains("Rétabli : confirmé par la sonde", html);
        Assert.Contains("Note : Volume reconstruit", html);
        var probes = WebUtility.HtmlDecode(await admin.GetStringAsync($"/services/{serviceId}?tab=probes", Ct));
        Assert.Contains("surveillance suspendue", probes);
        Assert.DoesNotContain("première observation à venir", probes);
        Assert.Contains("title=\"Données périmées\"", probes);
    }

    [Fact]
    public async Task The_incident_list_filters_by_state_and_service_and_keeps_its_filters()
    {
        var (app, admin, serviceId, incident) = await IncidentAsync(pg);
        await using var _ = app;

        var active = await (await admin.GetAsync($"/incidents?status=active&service={serviceId}", Ct)).TextAsync();
        var resolved = await (await admin.GetAsync("/incidents?status=resolved", Ct)).TextAsync();

        Assert.Contains($"/incidents/{incident.Id}?status=active&service={serviceId}", active);
        Assert.Contains("Aucun incident pour ces filtres", resolved);
        Assert.Contains("1 service · 1 incident actif", await EnergyViewTests.TextAsync(admin, "/"));
    }

    [Fact]
    public async Task Untrusted_filters_neither_fail_nor_leak_into_redirects()
    {
        var (app, admin, _, incident) = await IncidentAsync(pg);
        await using var _ = app;

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/incidents?from=0001-01-01&to=9999-12-31", Ct)).StatusCode);
        var acknowledged = await admin.PostFormAsync($"/incidents/{incident.Id}/acknowledge?status=%C3%A9t%C3%A9%0D%0A", [],
            tokenPage: $"/incidents/{incident.Id}");

        Assert.Equal($"/incidents/{incident.Id}?notice=acknowledged", acknowledged.Location());
    }

    [Fact]
    public async Task An_immediate_check_on_a_suspended_service_says_it_changes_no_incident()
    {
        var (app, admin, serviceId, _) = await IncidentAsync(pg);
        await using var _ = app;
        await using var db = app.Db();
        await db.Services.ExecuteUpdateAsync(u => u.SetProperty(s => s.Mode, ServiceMode.Suspended), Ct);
        var probeId = await db.Probes.Select(p => p.Id).SingleAsync(Ct);

        var queued = await admin.PostFormAsync($"/probes/{probeId}/check", new() { ["key"] = Guid.NewGuid().ToString() },
            tokenPage: $"/services/{serviceId}?tab=probes");

        Assert.Contains("sans effet sur les incidents", await (await admin.GetAsync(queued.Location(), Ct)).TextAsync());
    }

    [Fact]
    public async Task A_maintenance_is_bounded_protected_by_the_mode_revision_and_ends_on_request()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        var serviceId = await InventoryTests.ServiceAsync(admin, "Plex");
        var page = $"/services/{serviceId}";
        Task<HttpResponseMessage> ModeAsync(string mode, int revision, string? minutes = null) => admin.PostFormAsync($"/services/{serviceId}/mode",
            new() { ["mode"] = mode, ["modeRevision"] = revision.ToString(), ["durationMinutes"] = minutes ?? "", ["reason"] = "Mise à jour" }, tokenPage: page);

        Assert.EndsWith("?error=duration", (await ModeAsync("Maintenance", 0, "3")).Location());
        Assert.Equal(page, (await ModeAsync("Maintenance", 0, "60")).Location());
        Assert.EndsWith("?error=mode-conflict", (await ModeAsync("Suspended", 0)).Location());
        await using var db = app.Db();
        var maintenance = await db.Maintenances.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((TimeSpan.FromHours(1), "Mise à jour", (DateTimeOffset?)null), (maintenance.EndsAt - maintenance.StartedAt, maintenance.Reason, maintenance.EndedAt));
        Assert.Contains("En maintenance jusqu’au", await (await admin.GetAsync(page, Ct)).TextAsync());

        Assert.Equal(page, (await ModeAsync("Suspended", 1)).Location());

        var service = await db.Services.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((ServiceMode.Suspended, 2), (service.Mode, service.ModeRevision));
        Assert.NotNull(await db.Maintenances.Select(m => m.EndedAt).SingleAsync(Ct));
        Assert.Equal(2, await db.AuditEvents.CountAsync(e => e.Action == "service.mode" && e.TargetId == serviceId, Ct));
        Assert.Contains("Suspendu", await (await admin.GetAsync("/", Ct)).TextAsync());
    }
}
