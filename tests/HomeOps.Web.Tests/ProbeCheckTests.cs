using HomeOps.Data;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>REC10 (Web) : contrôle immédiat mis en file une fois, espacé de 10 s ; dernier résultat de la révision courante.</summary>
public sealed class ProbeCheckTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_immediate_check_is_queued_once_and_spaced_by_ten_seconds()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        var serviceId = await InventoryTests.ServiceAsync(admin, "Jellyfin");
        await InventoryTests.AddProbeAsync(admin, serviceId, "HTTP", "https://192.0.2.40/");
        await using var db = app.Db();
        var probeId = await db.Probes.Select(p => p.Id).SingleAsync(Ct);
        Task<HttpResponseMessage> CheckAsync(Guid key) => admin.PostFormAsync($"/probes/{probeId}/check", new() { ["key"] = key.ToString() },
            tokenPage: $"/services/{serviceId}?tab=probes");
        var key = Guid.NewGuid();

        Assert.EndsWith("&check=queued", (await CheckAsync(key)).Location());
        Assert.EndsWith("&check=queued", (await CheckAsync(key)).Location()); // double envoi de la même page
        Assert.EndsWith("&error=in-progress", (await CheckAsync(Guid.NewGuid())).Location());
        await db.CheckRequests.ExecuteUpdateAsync(u => u.SetProperty(r => r.State, CheckRequestState.Done), Ct);
        Assert.EndsWith("&error=too-soon", (await CheckAsync(Guid.NewGuid())).Location());
        await db.CheckRequests.ExecuteUpdateAsync(u => u.SetProperty(r => r.RequestedAt, r => r.RequestedAt.AddSeconds(-11)), Ct);
        var queued = await CheckAsync(Guid.NewGuid());

        Assert.EndsWith("&check=queued", queued.Location());
        Assert.Contains("Contrôle demandé", await (await admin.GetAsync(queued.Location(), Ct)).TextAsync());
        Assert.Equal(2, await db.CheckRequests.CountAsync(Ct));
    }

    [Fact]
    public async Task The_last_result_shown_is_the_one_of_the_current_revision()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        var serviceId = await InventoryTests.ServiceAsync(admin, "NAS");
        await InventoryTests.AddProbeAsync(admin, serviceId, "TCP", "192.0.2.50", "Tcp", "443");
        await using var db = app.Db();
        var probe = await db.Probes.AsNoTracking().SingleAsync(Ct);
        db.ProbeResults.Add(new ProbeResult
        {
            Id = Guid.NewGuid(), ExecutionId = Guid.NewGuid(), ProbeId = probe.Id, ProbeRevision = probe.Revision, StartedAt = DateTimeOffset.UtcNow,
            ObservedAt = DateTimeOffset.UtcNow, DurationMs = 12, Outcome = ProbeOutcome.Fail, ErrorCode = "CONNECTION_REFUSED",
        });
        await db.SaveChangesAsync(Ct);
        var page = $"/services/{serviceId}?tab=probes";

        var failed = await (await admin.GetAsync(page, Ct)).TextAsync();
        Assert.Contains("Échec", failed);
        Assert.Contains("12 ms · connexion refusée", failed);

        await admin.PostFormAsync($"/probes/{probe.Id}", new()
        {
            ["Name"] = "TCP", ["Type"] = "Tcp", ["Target"] = "192.0.2.51", ["Port"] = "443", ["Revision"] = probe.Revision.ToString(),
        }, tokenPage: $"/probes/{probe.Id}/edit");
        Assert.Contains("Aucun résultat", await (await admin.GetAsync(page, Ct)).TextAsync());
        Assert.Null(await db.Probes.Select(p => p.NextDueAt).SingleAsync(Ct));
    }
}
