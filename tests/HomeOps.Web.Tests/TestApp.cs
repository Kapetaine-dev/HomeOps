using System.Net;
using System.Text.RegularExpressions;
using HomeOps.Data;
using HomeOps.Data.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HomeOps.Web.Tests;

/// <summary>L'application complète, sur une base PostgreSQL neuve et des secrets de test propres à chaque test.</summary>
public sealed partial class TestApp : WebApplicationFactory<Program>
{
    public const string BootstrapSecret = "bootstrap-secret-for-tests-0123456789abcdef";
    public const string KioskSecret = "kiosk-secret-for-tests-0123456789abcdef-0123";
    public const string Login = "Admin";
    public const string Password = "correct horse battery staple";

    private readonly string connectionString;
    private readonly string directory;
    private readonly int attemptsPerMinute;
    private readonly TimeProvider? clock;
    private readonly Action<IWebHostBuilder>? configure;

    private TestApp(string connectionString, string directory, int attemptsPerMinute, TimeProvider? clock,
        Action<IWebHostBuilder>? configure)
    {
        this.connectionString = connectionString;
        this.directory = directory;
        this.attemptsPerMinute = attemptsPerMinute;
        this.clock = clock;
        this.configure = configure;
    }

    public string KioskSecretFile => Path.Combine(directory, "kiosk_secret");

    public static async Task<TestApp> CreateAsync(PostgresFixture pg, int attemptsPerMinute = 1000, TimeProvider? clock = null,
        Action<IWebHostBuilder>? configure = null)
    {
        var connectionString = await pg.CreateDatabaseAsync("t" + Guid.NewGuid().ToString("N"));
        await PostgresFixture.MigrateAsync(connectionString);
        var directory = Directory.CreateTempSubdirectory("homeops-tests-").FullName;
        await File.WriteAllTextAsync(Path.Combine(directory, "bootstrap_secret"), BootstrapSecret);
        await File.WriteAllTextAsync(Path.Combine(directory, "kiosk_secret"), KioskSecret);
        return new TestApp(connectionString, directory, attemptsPerMinute, clock, configure);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:HomeOps", connectionString);
        builder.UseSetting("HomeOps:BootstrapSecretFile", Path.Combine(directory, "bootstrap_secret"));
        builder.UseSetting("HomeOps:KioskSecretFile", KioskSecretFile);
        builder.UseSetting("HomeOps:AuthAttemptsPerMinute", attemptsPerMinute.ToString());
        // Politique réseau des tests : plage de documentation 192.0.2.0/24 (jamais routée), ports 80 et 443.
        builder.UseSetting("HomeOps:Targets:Networks:0", "192.0.2.0/24");
        builder.UseSetting("HomeOps:Targets:Ports:0", "80");
        builder.UseSetting("HomeOps:Targets:Ports:1", "443");
        if (clock is not null)
            builder.ConfigureTestServices(services => services.AddSingleton(clock));
        configure?.Invoke(builder);
    }

    public HttpClient Browser() =>
        CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    public HomeOpsDbContext Db() => PostgresFixture.Context(connectionString);

    public async Task<HttpResponseMessage> InitializeAsync(HttpClient browser, string? secret = null) =>
        await browser.PostFormAsync("/setup", new()
        {
            ["Secret"] = secret ?? BootstrapSecret, ["Login"] = Login, ["Password"] = Password, ["Confirmation"] = Password,
        }, tokenPage: "/setup");

    public static Task<HttpResponseMessage> LoginAsync(HttpClient browser, string password = Password, string login = Login) =>
        browser.PostFormAsync("/auth/login", new() { ["Login"] = login, ["Password"] = password });

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Directory.Delete(directory, recursive: true);
    }
}

/// <summary>Horloge pilotée par le test.</summary>
public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

public static partial class Forms
{
    /// <summary>Récupère le jeton anti-CSRF d'une page puis poste le formulaire, comme un navigateur.</summary>
    public static async Task<HttpResponseMessage> PostFormAsync(this HttpClient browser, string action,
        Dictionary<string, string> fields, string? tokenPage = null)
    {
        fields["__RequestVerificationToken"] = await TokenAsync(browser, tokenPage ?? action);
        return await browser.PostAsync(action, new FormUrlEncodedContent(fields));
    }

    public static async Task<string> TokenAsync(HttpClient browser, string page)
    {
        var match = Token().Match(await browser.GetStringAsync(page));
        return match.Success ? match.Groups[1].Value : throw new InvalidOperationException($"Aucun jeton anti-CSRF sur {page}.");
    }

    public static async Task<string> TextAsync(this HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    public static string? Location(this HttpResponseMessage response) => response.Headers.Location?.OriginalString;

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Token();
}
