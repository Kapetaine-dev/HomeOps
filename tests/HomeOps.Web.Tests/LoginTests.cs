using System.Net;
using HomeOps.Data.Tests;
using HomeOps.Web.Controllers;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>REC02 : verrouillage après 5 échecs, débit limité, message générique (REQ-A04, REQ-A05).</summary>
public sealed class LoginTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Five_failures_lock_the_account_behind_a_generic_message()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var browser = app.Browser();
        await app.InitializeAsync(browser);

        for (var i = 0; i < 5; i++)
        {
            var failed = await TestApp.LoginAsync(browser, password: "mauvais mot de passe !");
            Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
            Assert.Contains(AuthController.Failure, await failed.TextAsync());
        }

        var locked = await TestApp.LoginAsync(browser);
        Assert.Equal(HttpStatusCode.BadRequest, locked.StatusCode);
        Assert.Contains(AuthController.Failure, await locked.TextAsync());

        var unknown = await TestApp.LoginAsync(browser, login: "inconnu");
        Assert.Contains(AuthController.Failure, await unknown.TextAsync());

        await using (var db = app.Db())
            await db.AdminAccounts.ExecuteUpdateAsync(u => u.SetProperty(a => a.LockoutUntil, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct);
        var unlocked = await TestApp.LoginAsync(browser);
        Assert.Equal(HttpStatusCode.Redirect, unlocked.StatusCode);
        Assert.Equal("/", unlocked.Location());
    }

    [Fact]
    public async Task Admin_cookie_is_a_secure_http_only_session_cookie()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var browser = app.Browser();
        await app.InitializeAsync(browser);

        var response = await TestApp.LoginAsync(browser);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("__Host-HomeOps-Admin=")).ToLowerInvariant();
        Assert.Contains("secure", cookie);
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=lax", cookie);
        Assert.Contains("path=/", cookie);
        Assert.DoesNotContain("expires", cookie);
    }

    [Fact]
    public async Task Login_attempts_are_limited_per_address()
    {
        await using var app = await TestApp.CreateAsync(pg, attemptsPerMinute: 10);
        var browser = app.Browser();
        await app.InitializeAsync(browser);
        var token = await Forms.TokenAsync(browser, "/auth/login");

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
            statuses.Add((await browser.PostAsync("/auth/login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Login"] = "inconnu", ["Password"] = "mauvais", ["__RequestVerificationToken"] = token,
            }), Ct)).StatusCode);

        Assert.All(statuses.Take(9), s => Assert.Equal(HttpStatusCode.BadRequest, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }
}
