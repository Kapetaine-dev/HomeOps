using System.Net;
using HomeOps.Data;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>REC13 et REC14 (Web) : acquittement, notes, écran Incidents, modes de surveillance et vue d'ensemble.</summary>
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

    [Fact]
    public async Task The_incident_list_filters_by_state_and_service_and_keeps_its_filters()
    {
        var (app, admin, serviceId, incident) = await IncidentAsync(pg);
        await using var _ = app;

        var active = await (await admin.GetAsync($"/incidents?status=active&service={serviceId}", Ct)).TextAsync();
        var resolved = await (await admin.GetAsync("/incidents?status=resolved", Ct)).TextAsync();

        Assert.Contains($"/incidents/{incident.Id}?status=active&service={serviceId}", active);
        Assert.Contains("Aucun incident pour ces filtres", resolved);
        Assert.Contains("1 incident actif", await (await admin.GetAsync("/", Ct)).TextAsync());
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
