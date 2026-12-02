using System.Net;
using HomeOps.Data;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>REC16 (Web) et REG-02 à REG-04 : réglages validés, courriel de test limité, indisponibilité SMTP affichée.</summary>
public sealed class SettingsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dictionary<string, string> Form(uint version, string email = "admin@example.com", string zone = "Europe/Paris",
        string interval = "120") => new()
    {
        ["NotificationEmail"] = email, ["Timezone"] = zone, ["DefaultIntervalSeconds"] = interval, ["DefaultTimeoutSeconds"] = "5",
        ["DefaultFailThreshold"] = "3", ["DefaultSuccessThreshold"] = "2", ["TlsWarningDays"] = "21", ["ReduceMotion"] = "true",
        ["Version"] = version.ToString(),
    };

    [Fact]
    public async Task Settings_are_validated_saved_and_protected_against_concurrent_edits()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        await using var db = app.Db();
        var version = await db.InstanceSettings.Select(s => s.Version).SingleAsync(Ct);

        var invalid = await admin.PostFormAsync("/settings", Form(version, "Admin <admin@example.com>", "Paris", "10"), tokenPage: "/settings");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var text = await invalid.TextAsync();
        Assert.Contains("adresse électronique seule", text);
        Assert.Contains("fuseau IANA", text);
        Assert.Contains("entre 30 et 3600 secondes", text);

        Assert.Equal("/settings?notice=saved", (await admin.PostFormAsync("/settings", Form(version), tokenPage: "/settings")).Location());
        var saved = await db.InstanceSettings.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(("admin@example.com", 120, (short)21, true), (saved.NotificationEmail, saved.DefaultIntervalSeconds, saved.TlsWarningDays, saved.ReduceMotion));
        Assert.True(await db.AuditEvents.AnyAsync(e => e.Action == "settings.update", Ct));

        var stale = await admin.PostFormAsync("/settings", Form(version, interval: "300"), tokenPage: "/settings");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(120, await db.InstanceSettings.Select(s => s.DefaultIntervalSeconds).SingleAsync(Ct));
    }

    [Fact]
    public async Task A_test_mail_needs_a_recipient_and_is_limited_to_one_per_minute()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        Task<HttpResponseMessage> TestAsync() => admin.PostFormAsync("/settings/email-test", [], tokenPage: "/settings");

        Assert.EndsWith("error=no-recipient", (await TestAsync()).Location());
        await using var db = app.Db();
        await db.InstanceSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.NotificationEmail, "admin@example.com"), Ct);
        Assert.EndsWith("notice=test-queued", (await TestAsync()).Location());
        Assert.EndsWith("error=too-soon", (await TestAsync()).Location());

        var test = await db.Notifications.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((NotificationType.Test, NotificationState.Pending, "admin@example.com"), (test.Type, test.State, test.Recipient));
        var page = await (await admin.GetAsync("/settings", Ct)).TextAsync();
        Assert.Contains("envoi en cours", page);
        Assert.Contains("non configuré : aucun courriel ne peut partir", page);
    }

    [Fact]
    public async Task A_failed_mail_is_reported_without_touching_availability()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        await using var db = app.Db();
        db.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(), EventKey = "test:1", Recipient = "admin@example.com", Type = NotificationType.Test, State = NotificationState.Failed,
            Attempts = 3, LastError = "SMTP_CONNECTION", CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-20),
        });
        await db.SaveChangesAsync(Ct);

        Assert.Contains("Courriels en difficulté", await (await admin.GetAsync("/", Ct)).TextAsync());
        Assert.Contains("relais SMTP injoignable", await (await admin.GetAsync("/settings", Ct)).TextAsync());

        // Relais repris : un envoi plus récent a réussi, l'alerte retombe.
        db.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(), EventKey = "test:2", Recipient = "admin@example.com", Type = NotificationType.Test, State = NotificationState.Sent,
            Attempts = 1, CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
        });
        await db.SaveChangesAsync(Ct);
        Assert.DoesNotContain("Courriels en difficulté", await (await admin.GetAsync("/", Ct)).TextAsync());
    }
}
