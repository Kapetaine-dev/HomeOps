using System.Net;
using HomeOps.Data;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>Santé (spec §14.1, §19.1, REQ-DEP02) et en-têtes de sécurité (REQ-SEC05).</summary>
public sealed class HealthTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Liveness_answers_without_initialization_or_detail()
    {
        await using var app = await TestApp.CreateAsync(pg);

        var live = await app.Browser().GetAsync("/health/live", Ct);

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("Healthy", await live.TextAsync());
    }

    [Fact]
    public async Task Readiness_requires_a_recent_worker_heartbeat()
    {
        var clock = new TestClock(DateTimeOffset.UtcNow);
        await using var app = await TestApp.CreateAsync(pg, clock: clock);
        var browser = app.Browser();

        var waiting = await browser.GetAsync("/health/ready", Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, waiting.StatusCode);
        Assert.Equal("Unhealthy", await waiting.TextAsync());

        await using (var db = app.Db())
            Assert.True(await db.TryBeatAsync(clock.Now, TimeSpan.Zero, Ct));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/health/ready", Ct)).StatusCode);

        // Arrêt propre du worker : readiness en défaut aussitôt.
        await using (var db = app.Db())
            await db.MarkStoppingAsync(Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await browser.GetAsync("/health/ready", Ct)).StatusCode);
        await using (var db = app.Db())
            Assert.True(await db.TryBeatAsync(clock.Now, TimeSpan.Zero, Ct));

        clock.Now += WorkerHealth.MaxAge + TimeSpan.FromSeconds(1);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await browser.GetAsync("/health/ready", Ct)).StatusCode);
    }

    [Fact]
    public async Task Readiness_fails_when_the_schema_does_not_match_this_version()
    {
        var clock = new TestClock(DateTimeOffset.UtcNow);
        await using var app = await TestApp.CreateAsync(pg, clock: clock);
        await using var db = app.Db();
        Assert.True(await db.TryBeatAsync(clock.Now, TimeSpan.Zero, Ct));

        await db.Database.ExecuteSqlRawAsync("""
            DELETE FROM migrations."__EFMigrationsHistory"
            WHERE migration_id = (SELECT max(migration_id) FROM migrations."__EFMigrationsHistory")
            """, Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await app.Browser().GetAsync("/health/ready", Ct)).StatusCode);
    }

    [Fact]
    public async Task Pages_carry_the_security_headers()
    {
        await using var app = await TestApp.CreateAsync(pg);

        var page = await app.Browser().GetAsync("/setup", Ct);

        var csp = Assert.Single(page.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'self'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Equal("nosniff", Assert.Single(page.Headers.GetValues("X-Content-Type-Options")));
        // Adresse de la page envoyée à HomeOps seul, jamais aux autres sites (ARB-R53).
        Assert.Equal("same-origin", Assert.Single(page.Headers.GetValues("Referrer-Policy")));
    }
}
