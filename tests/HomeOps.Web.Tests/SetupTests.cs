using System.Net;
using System.Text.RegularExpressions;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>REC01 : initialisation unique, atomique, puis définitivement fermée (REQ-A01, REQ-A02, REQ-A03).</summary>
public sealed class SetupTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Wrong_secret_creates_no_account()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var response = await app.InitializeAsync(app.Browser(), secret: "wrong-secret-wrong-secret-wrong-secret");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var db = app.Db();
        Assert.False(await db.AdminAccounts.AnyAsync(Ct));
        Assert.False(await db.InstanceSettings.AnyAsync(s => s.InitializedAt != null, Ct));
    }

    [Fact]
    public async Task Short_or_compromised_passwords_are_refused()
    {
        await using var app = await TestApp.CreateAsync(pg);
        foreach (var password in new[] { "trop court", "passwordpassword", new string('x', 129) })
        {
            var response = await app.Browser().PostFormAsync("/setup", new()
            {
                ["Secret"] = TestApp.BootstrapSecret, ["Login"] = TestApp.Login, ["Password"] = password, ["Confirmation"] = password,
            });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            // Le focus va au champ en erreur, et à lui seul (REQ-ACC03).
            var page = await response.TextAsync();
            Assert.Matches("""<input id="Password"[^>]* aria-invalid="true" autofocus""", page);
            Assert.Single(Regex.Matches(page, @"\sautofocus"));
        }
        await using var db = app.Db();
        Assert.False(await db.AdminAccounts.AnyAsync(Ct));
    }

    [Fact]
    public async Task Concurrent_setups_create_exactly_one_account()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var browsers = Enumerable.Range(0, 4).Select(_ => app.Browser()).ToList();
        var tokens = await Task.WhenAll(browsers.Select(b => Forms.TokenAsync(b, "/setup")));

        var responses = await Task.WhenAll(browsers.Select((b, i) => b.PostAsync("/setup", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["Secret"] = TestApp.BootstrapSecret, ["Login"] = TestApp.Login, ["Password"] = TestApp.Password,
                ["Confirmation"] = TestApp.Password, ["__RequestVerificationToken"] = tokens[i],
            }), Ct)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        await using var db = app.Db();
        Assert.Equal(1, await db.AdminAccounts.CountAsync(Ct));
    }

    [Fact]
    public async Task Setup_closes_for_good_without_opening_a_session()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var browser = app.Browser();

        var created = await app.InitializeAsync(browser);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Contains(TestApp.Login, await created.TextAsync());
        Assert.False(created.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith("__Host-HomeOps-Admin")));

        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/setup", Ct)).StatusCode);
        var again = await browser.PostFormAsync("/setup", new()
        {
            ["Secret"] = TestApp.BootstrapSecret, ["Login"] = "autre", ["Password"] = TestApp.Password,
            ["Confirmation"] = TestApp.Password,
        }, tokenPage: "/auth/login");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("/auth/login?returnUrl=%2F", (await browser.GetAsync("/", Ct)).Location());

        await using var db = app.Db();
        var admin = await db.AdminAccounts.SingleAsync(Ct);
        Assert.Equal(TestApp.Login, admin.Login);
        Assert.DoesNotContain(TestApp.Password, admin.PasswordHash);
        Assert.StartsWith("AQAAAA", admin.PasswordHash);
    }
}
