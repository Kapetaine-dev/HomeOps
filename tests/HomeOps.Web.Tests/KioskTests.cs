using System.Net;
using System.Text.Json;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>REC04 : session kiosque distincte, en lecture seule, révoquée par la rotation du secret (REQ-A08, REQ-A09).</summary>
public sealed class KioskTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> KioskAsync(TestApp app)
    {
        await app.InitializeAsync(app.Browser());
        var kiosk = app.Browser();
        var activated = await kiosk.PostFormAsync("/kiosk/activate", new() { ["KioskSecret"] = TestApp.KioskSecret });
        Assert.Equal("/kiosk", activated.Location());
        return kiosk;
    }

    [Fact]
    public async Task Kiosk_reads_its_minimal_view_but_never_reaches_administration()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var kiosk = await KioskAsync(app);
        await using var db = app.Db();
        var hash = await db.AdminAccounts.Select(a => a.PasswordHash).SingleAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, (await kiosk.GetAsync("/kiosk", Ct)).StatusCode);
        var snapshot = JsonDocument.Parse(await kiosk.GetStringAsync("/api/kiosk", Ct)).RootElement;
        Assert.Equal(["generatedAt", "services"], snapshot.EnumerateObject().Select(p => p.Name));

        Assert.StartsWith("/auth/login", (await kiosk.GetAsync("/profile", Ct)).Location());
        var forged = await kiosk.PostAsync("/profile/password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["CurrentPassword"] = TestApp.Password, ["NewPassword"] = "kiosque malveillant !!", ["Confirmation"] = "kiosque malveillant !!",
            ["__RequestVerificationToken"] = await Forms.TokenAsync(kiosk, "/kiosk/activate"),
        }), Ct);
        Assert.StartsWith("/auth/login", forged.Location());
        Assert.Equal(hash, await db.AdminAccounts.Select(a => a.PasswordHash).SingleAsync(Ct));
    }

    [Fact]
    public async Task Admin_session_does_not_open_the_kiosk()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var admin = app.Browser();
        await app.InitializeAsync(admin);
        await TestApp.LoginAsync(admin);

        Assert.Equal("/kiosk/activate", (await admin.GetAsync("/kiosk", Ct)).Location());
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/kiosk", Ct)).StatusCode);
    }

    [Fact]
    public async Task Kiosk_secret_is_only_accepted_posted_and_correct()
    {
        await using var app = await TestApp.CreateAsync(pg);
        await app.InitializeAsync(app.Browser());
        var browser = app.Browser();

        await browser.GetAsync($"/kiosk/activate?KioskSecret={TestApp.KioskSecret}", Ct);
        Assert.Equal("/kiosk/activate", (await browser.GetAsync("/kiosk", Ct)).Location());

        var wrong = await browser.PostFormAsync("/kiosk/activate", new() { ["KioskSecret"] = "pas-le-bon-secret-pas-le-bon-secret" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    [Fact]
    public async Task Rotating_the_kiosk_secret_revokes_kiosk_sessions()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var kiosk = await KioskAsync(app);

        await File.WriteAllTextAsync(app.KioskSecretFile, "nouveau-secret-kiosque-0123456789abcdef-0123", Ct);

        Assert.Equal("/kiosk/activate", (await kiosk.GetAsync("/kiosk", Ct)).Location());
        Assert.Equal(HttpStatusCode.Unauthorized, (await kiosk.GetAsync("/api/kiosk", Ct)).StatusCode);
    }
}
