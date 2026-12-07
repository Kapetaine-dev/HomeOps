using System.Net;
using HomeOps.Data;
using HomeOps.Data.Tests;
using HomeOps.Web.Auth;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>
/// REC03 : expiration, déconnexion, changement de mot de passe et récupération locale (REQ-A05 à REQ-A07, REQ-A10) ; l'actualisation
/// automatique ne repousse pas l'inactivité (DEC03).
/// </summary>
public sealed class SessionTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string NewPassword = "un tout nouveau mot de passe";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> LoggedInAsync(TestApp app)
    {
        var browser = app.Browser();
        Assert.Equal(HttpStatusCode.Redirect, (await TestApp.LoginAsync(browser)).StatusCode);
        return browser;
    }

    [Fact]
    public async Task Logout_revokes_the_session_on_the_server()
    {
        await using var app = await TestApp.CreateAsync(pg);
        await app.InitializeAsync(app.Browser());
        var browser = await LoggedInAsync(app);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/profile", Ct)).StatusCode);

        var logout = await browser.PostFormAsync("/auth/logout", [], tokenPage: "/profile");
        Assert.Equal("/auth/login", logout.Location());
        Assert.Equal("/auth/login?returnUrl=%2Fprofile", (await browser.GetAsync("/profile", Ct)).Location());

        await using var db = app.Db();
        Assert.All(await db.AuthSessions.ToListAsync(Ct), s => Assert.NotNull(s.RevokedAt));
    }

    [Fact]
    public async Task Changing_the_password_closes_every_admin_session()
    {
        await using var app = await TestApp.CreateAsync(pg);
        await app.InitializeAsync(app.Browser());
        var desktop = await LoggedInAsync(app);
        var phone = await LoggedInAsync(app);

        var changed = await desktop.PostFormAsync("/profile/password", new()
        {
            ["CurrentPassword"] = TestApp.Password, ["NewPassword"] = NewPassword, ["Confirmation"] = NewPassword,
        }, tokenPage: "/profile");

        Assert.Equal("/auth/login?changed=1", changed.Location());
        Assert.StartsWith("/auth/login", (await desktop.GetAsync("/profile", Ct)).Location());
        Assert.StartsWith("/auth/login", (await phone.GetAsync("/profile", Ct)).Location());
        Assert.Equal(HttpStatusCode.BadRequest, (await TestApp.LoginAsync(app.Browser())).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await TestApp.LoginAsync(app.Browser(), NewPassword)).StatusCode);
    }

    [Fact]
    public async Task Expired_session_is_refused_and_the_pending_action_is_not_replayed()
    {
        await using var app = await TestApp.CreateAsync(pg);
        await app.InitializeAsync(app.Browser());
        var browser = await LoggedInAsync(app);
        var token = await Forms.TokenAsync(browser, "/profile");
        await using var db = app.Db();
        var hash = await db.AdminAccounts.Select(a => a.PasswordHash).SingleAsync(Ct);

        await db.AuthSessions.ExecuteUpdateAsync(u => u.SetProperty(s => s.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)), Ct);
        var change = await browser.PostAsync("/profile/password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["CurrentPassword"] = TestApp.Password, ["NewPassword"] = NewPassword, ["Confirmation"] = NewPassword,
            ["__RequestVerificationToken"] = token,
        }), Ct);

        Assert.Equal("/auth/login?returnUrl=%2F", change.Location());
        Assert.Equal(hash, await db.AdminAccounts.Select(a => a.PasswordHash).SingleAsync(Ct));
    }

    [Fact]
    public async Task Automatic_refresh_does_not_extend_the_admin_session()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero));
        await using var app = await TestApp.CreateAsync(pg, clock: clock);
        await app.InitializeAsync(app.Browser());
        var browser = await LoggedInAsync(app);
        var start = clock.Now;
        await using var db = app.Db();
        Task<DateTimeOffset> ExpiresAsync() => db.AuthSessions.AsNoTracking().Select(s => s.ExpiresAt).SingleAsync(Ct);

        clock.Now = start.AddMinutes(20);
        var poll = await browser.GetAsync("/summary", Ct);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        Assert.Equal("no-store", poll.Headers.CacheControl?.ToString());
        Assert.Contains("<time datetime=\"2026-12-07T09:20:00Z\">", await poll.TextAsync());
        Assert.Equal(start.AddMinutes(30), await ExpiresAsync());

        var home = await browser.GetAsync("/", Ct);
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Contains("data-refresh=\"/summary\"", await home.TextAsync());
        Assert.Equal(start.AddMinutes(50), await ExpiresAsync());

        clock.Now = start.AddMinutes(51);
        Assert.Equal("/auth/login?returnUrl=%2Fsummary", (await browser.GetAsync("/summary", Ct)).Location());
    }

    [Fact]
    public async Task A_kiosk_refreshing_in_the_admin_browser_does_not_extend_the_admin_session()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero));
        await using var app = await TestApp.CreateAsync(pg, clock: clock);
        await app.InitializeAsync(app.Browser());
        var browser = await LoggedInAsync(app);
        Assert.Equal("/kiosk", (await browser.PostFormAsync("/kiosk/activate", new() { ["KioskSecret"] = TestApp.KioskSecret })).Location());
        var start = clock.Now;

        clock.Now = start.AddMinutes(20);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/kiosk/summary", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/kiosk", Ct)).StatusCode);

        await using var db = app.Db();
        Assert.Equal(start.AddMinutes(30), await db.AuthSessions.AsNoTracking()
            .Where(s => s.PrincipalType == PrincipalType.Admin).Select(s => s.ExpiresAt).SingleAsync(Ct));
    }

    [Fact]
    public async Task Account_page_tells_the_previous_login_apart_from_the_current_session()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));
        await using var app = await TestApp.CreateAsync(pg, clock: clock);
        await app.InitializeAsync(app.Browser());
        await LoggedInAsync(app);
        clock.Now = clock.Now.AddHours(1);
        var browser = await LoggedInAsync(app);

        var page = await (await browser.GetAsync("/profile", Ct)).TextAsync();
        Assert.Contains("<dt>Dernière connexion réussie</dt><dd>30/11/2026 10:00</dd>", page);
        Assert.Contains("Connecté sur ce navigateur depuis le 30/11/2026 11:00.", page);
    }

    [Fact]
    public async Task Wrong_current_passwords_count_toward_the_lockout()
    {
        await using var app = await TestApp.CreateAsync(pg);
        await app.InitializeAsync(app.Browser());
        var browser = await LoggedInAsync(app);

        for (var i = 0; i < 5; i++)
            await browser.PostFormAsync("/profile/password", new()
            {
                ["CurrentPassword"] = "pas le bon mot de passe", ["NewPassword"] = NewPassword, ["Confirmation"] = NewPassword,
            }, tokenPage: "/profile");

        var refused = await browser.PostFormAsync("/profile/password", new()
        {
            ["CurrentPassword"] = TestApp.Password, ["NewPassword"] = NewPassword, ["Confirmation"] = NewPassword,
        }, tokenPage: "/profile");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Trop de tentatives", await refused.TextAsync());
    }

    [Fact]
    public async Task Local_recovery_resets_the_password_and_revokes_sessions_without_reopening_setup()
    {
        await using var app = await TestApp.CreateAsync(pg);
        await app.InitializeAsync(app.Browser());
        var browser = await LoggedInAsync(app);
        await using (var db = app.Db())
            await db.AdminAccounts.ExecuteUpdateAsync(u => u.SetProperty(a => a.LockoutUntil, DateTimeOffset.UtcNow.AddMinutes(10)), Ct);

        Assert.Null(await AdminRecovery.ResetAsync(app.Services, NewPassword, NewPassword, Ct));

        Assert.StartsWith("/auth/login", (await browser.GetAsync("/profile", Ct)).Location());
        Assert.Equal(HttpStatusCode.Redirect, (await TestApp.LoginAsync(app.Browser(), NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Browser().GetAsync("/setup", Ct)).StatusCode);
        await using var check = app.Db();
        Assert.True(await check.AuditEvents.AnyAsync(e => e.ActorType == ActorType.Operator && e.Action == "account.recovery", Ct));
    }
}
