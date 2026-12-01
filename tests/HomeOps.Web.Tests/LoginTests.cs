using System.Net;
using System.Text.RegularExpressions;
using HomeOps.Data.Tests;
using HomeOps.Web.Controllers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HomeOps.Web.Tests;

/// <summary>REC02 : verrouillage après 5 échecs, débit limité par client, message générique (REQ-A04, REQ-A05, §15.2).</summary>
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
    public async Task A_failed_login_moves_the_focus_to_the_announced_error()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var browser = app.Browser();
        await app.InitializeAsync(browser);

        var page = await (await TestApp.LoginAsync(browser, password: "mauvais mot de passe !")).TextAsync();

        Assert.Contains("""role="alert" tabindex="-1" autofocus>""", page);
        Assert.Single(Regex.Matches(page, @"\sautofocus"));
    }

    [Fact]
    public async Task Simultaneous_failures_still_lock_the_account()
    {
        await using var app = await TestApp.CreateAsync(pg);
        await app.InitializeAsync(app.Browser());
        var browsers = Enumerable.Range(0, 10).Select(_ => app.Browser()).ToList();
        var tokens = await Task.WhenAll(browsers.Select(b => Forms.TokenAsync(b, "/auth/login")));

        await Task.WhenAll(browsers.Select((b, i) => b.PostAsync("/auth/login", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["Login"] = TestApp.Login, ["Password"] = "mauvais mot de passe !", ["__RequestVerificationToken"] = tokens[i],
            }), Ct)));

        Assert.Equal(HttpStatusCode.BadRequest, (await TestApp.LoginAsync(app.Browser())).StatusCode);
        await using var db = app.Db();
        Assert.True(await db.AdminAccounts.AnyAsync(a => a.LockoutUntil > DateTimeOffset.UtcNow, Ct));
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

        // L'initialisation a consommé une tentative : 9 connexions passent, les suivantes sont refusées.
        Assert.All(statuses[..9], s => Assert.Equal(HttpStatusCode.BadRequest, s));
        Assert.All(statuses[9..], s => Assert.Equal(HttpStatusCode.TooManyRequests, s));
    }

    [Theory]
    [InlineData(null, HttpStatusCode.TooManyRequests)]
    [InlineData("10.0.0.0/8", HttpStatusCode.BadRequest)]
    public async Task Forwarded_client_addresses_are_believed_only_from_trusted_proxies(string? trusted, HttpStatusCode third)
    {
        await using var app = await TestApp.CreateAsync(pg, attemptsPerMinute: 2, configure: web =>
        {
            if (trusted is not null)
                web.UseSetting("HomeOps:TrustedProxies:0", trusted);
            web.ConfigureTestServices(services => services.AddSingleton<IStartupFilter, FromProxyAddress>());
        });
        var browser = app.Browser();

        var statuses = new List<HttpStatusCode>();
        for (var client = 1; client <= 3; client++)
        {
            browser.DefaultRequestHeaders.Remove("X-Forwarded-For");
            browser.DefaultRequestHeaders.Add("X-Forwarded-For", $"198.51.100.{client}");
            statuses.Add((await app.InitializeAsync(browser, secret: "pas-le-bon-secret")).StatusCode);
        }

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, third], statuses);
    }

    /// <summary>Connexion venant de 10.1.2.3 : TestServer laisse sinon l'adresse distante vide.</summary>
    private sealed class FromProxyAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, call) =>
            {
                http.Connection.RemoteIpAddress = IPAddress.Parse("10.1.2.3");
                return call(http);
            });
            next(app);
        };
    }
}
