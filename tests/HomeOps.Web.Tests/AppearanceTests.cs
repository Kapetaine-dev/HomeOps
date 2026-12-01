using System.Net;
using System.Text.RegularExpressions;
using HomeOps.Data;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>Thèmes (REQ-U08, spec §12.5) : choix global réservé à l'admin, appliqué au kiosque ; choix local avant connexion.</summary>
public sealed class AppearanceTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string HtmlTag(string page) => Regex.Replace(Regex.Match(page, "<html[^>]*>").Value, @"\s+", " ");

    [Fact]
    public async Task Pages_before_login_use_the_light_theme_and_allow_a_local_choice()
    {
        await using var app = await TestApp.CreateAsync(pg);

        var page = await (await app.Browser().GetAsync("/setup", Ct)).TextAsync();

        Assert.Equal("""<html lang="fr" data-theme="light" data-motion="auto" data-theme-scope="local">""", HtmlTag(page));
        Assert.Contains("""<button type="button" name="Theme" value="Dark" data-theme-pick="dark" """.TrimEnd(), page);
    }

    [Fact]
    public async Task The_admin_theme_choice_applies_to_the_instance_and_the_kiosk()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var admin = app.Browser();
        await app.InitializeAsync(admin);
        await TestApp.LoginAsync(admin);

        var chosen = await admin.PostFormAsync("/settings/theme", new() { ["Theme"] = "Red", ["ReturnUrl"] = "/profile" }, tokenPage: "/profile");

        Assert.Equal("/profile", chosen.Location());
        Assert.Equal("""<html lang="fr" data-theme="red" data-motion="auto" data-theme-scope="instance">""", HtmlTag(await (await admin.GetAsync("/profile", Ct)).TextAsync()));
        var kiosk = app.Browser();
        await kiosk.PostFormAsync("/kiosk/activate", new() { ["KioskSecret"] = TestApp.KioskSecret });
        var kioskPage = await (await kiosk.GetAsync("/kiosk", Ct)).TextAsync();
        Assert.Equal("""<html lang="fr" data-theme="red" data-motion="auto" data-theme-scope="instance">""", HtmlTag(kioskPage));
        Assert.DoesNotContain("theme-switch", kioskPage);
        await using var db = app.Db();
        Assert.True(await db.AuditEvents.AnyAsync(e => e.Action == "settings.theme" && e.ActorType == ActorType.Admin, Ct));
    }

    [Fact]
    public async Task Only_the_admin_can_change_the_instance_theme()
    {
        await using var app = await TestApp.CreateAsync(pg);
        await app.InitializeAsync(app.Browser());
        var anonymous = app.Browser();

        var refused = await anonymous.PostFormAsync("/settings/theme", new() { ["Theme"] = "Dark" }, tokenPage: "/auth/login");

        Assert.StartsWith("/auth/login", refused.Location());
        await using var db = app.Db();
        Assert.Equal(Theme.Light, await db.InstanceSettings.Select(s => s.ThemeDefault).SingleAsync(Ct));
    }

    [Fact]
    public async Task A_theme_choice_without_a_theme_is_refused()
    {
        await using var app = await TestApp.CreateAsync(pg);
        var admin = app.Browser();
        await app.InitializeAsync(admin);
        await TestApp.LoginAsync(admin);

        var refused = await admin.PostFormAsync("/settings/theme", new() { ["ReturnUrl"] = "/" }, tokenPage: "/");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task Reduced_motion_set_for_the_instance_is_applied()
    {
        await using var app = await TestApp.CreateAsync(pg);
        await app.InitializeAsync(app.Browser());
        await using (var db = app.Db())
            await db.InstanceSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.ReduceMotion, true), Ct);

        var page = await app.Browser().GetAsync("/auth/login", Ct);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("""<html lang="fr" data-theme="light" data-motion="reduced" data-theme-scope="local">""", HtmlTag(await page.TextAsync()));
    }
}
