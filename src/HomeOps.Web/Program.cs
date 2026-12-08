using System.Text.Encodings.Web;
using System.Text.Unicode;
using Microsoft.Extensions.WebEncoders;
using System.Threading.RateLimiting;
using HomeOps.Data;
using HomeOps.Data.Energy;
using HomeOps.Data.Monitoring;
using HomeOps.Web;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;
services.Configure<HomeOpsOptions>(builder.Configuration.GetSection(HomeOpsOptions.Section));
services.AddHomeOpsDb();

var dataProtection = services.AddDataProtection().SetApplicationName("HomeOps");
if (builder.Configuration[$"{HomeOpsOptions.Section}:{nameof(HomeOpsOptions.DataProtectionKeysPath)}"] is { } keys)
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keys));

services.AddSingleton(TimeProvider.System);
services.AddSingleton<Secrets>();
services.AddSingleton<PasswordPolicy>();
services.AddSingleton<InstanceState>();
services.AddSingleton<IPasswordHasher<AdminAccount>, PasswordHasher<AdminAccount>>();
services.AddScoped<Sessions>();
services.AddScoped<LoginGuard>();
services.AddScoped<Appearance>();
// Configuration invalide : arrêt au démarrage, avec la clé en cause.
services.AddSingleton(TargetPolicy.From(builder.Configuration));
services.AddSingleton(SmtpSettings.From(builder.Configuration));
services.AddSingleton(EnergySettings.From(builder.Configuration));
services.AddHealthChecks().AddCheck<ReadinessCheck>("ready");

services.AddAuthentication(Schemes.Admin)
    .AddScheme<SessionSchemeOptions, SessionHandler>(Schemes.Admin, o => o.PrincipalType = PrincipalType.Admin)
    .AddScheme<SessionSchemeOptions, SessionHandler>(Schemes.Kiosk, o => o.PrincipalType = PrincipalType.Kiosk);
services.AddAuthorization(o =>
{
    o.FallbackPolicy = new AuthorizationPolicyBuilder(Schemes.Admin).RequireRole(Schemes.Admin).Build();
    o.AddPolicy(Schemes.Kiosk, p => p.AddAuthenticationSchemes(Schemes.Kiosk).RequireRole(Schemes.Kiosk));
});
services.AddAntiforgery(o =>
{
    o.Cookie.Name = "__Host-HomeOps-Csrf";
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.SameSite = SameSiteMode.Strict;
});
services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(RateLimits.Auth, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = http.RequestServices.GetRequiredService<IOptions<HomeOpsOptions>>().Value.AuthAttemptsPerMinute,
            Window = TimeSpan.FromMinutes(1),
        }));
});
// Accents servis tels quels ; <, >, &, ' et " restent toujours échappés.
services.Configure<WebEncoderOptions>(o => o.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));
services.AddControllersWithViews(o =>
{
    o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    o.ModelBindingMessageProvider.SetAttemptedValueIsInvalidAccessor((value, _) => $"La valeur « {value} » n'est pas valide.");
});

var app = builder.Build();

// Commandes d'exploitation : même image, compte et secrets propres à la commande (REQ-B03, REQ-DEP03).
switch (args)
{
    case ["migrate"]:
        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>().Database.MigrateAsync();
        }
        catch (Exception e)
        {
            app.Logger.LogCritical(e, "Migration impossible : l'application ne doit pas démarrer.");
            Environment.ExitCode = 1;
        }
        return;
    case [AdminRecovery.Command]:
        Environment.ExitCode = await AdminRecovery.RunFromConsoleAsync(app.Services);
        return;
}

// §15.2 : X-Forwarded-For et -Proto crus des seuls proxies déclarés ; sans proxy déclaré, ignorés.
if (app.Services.GetRequiredService<IOptions<HomeOpsOptions>>().Value.TrustedProxies is { Length: > 0 } proxies)
{
    var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
    forwarded.KnownProxies.Clear();
    forwarded.KnownIPNetworks.Clear();
    foreach (var network in proxies)
        forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    app.UseForwardedHeaders(forwarded);
}
app.Use((http, next) =>
{
    // REQ-SEC05 : ressources locales uniquement, aucun script en ligne, aucune inclusion dans un cadre.
    var headers = http.Response.Headers;
    headers.ContentSecurityPolicy = "default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'; object-src 'none'";
    headers.XContentTypeOptions = "nosniff";
    // Adresse de la page transmise à HomeOps seul : le service worker y revient après un formulaire envoyé hors réseau.
    headers["Referrer-Policy"] = "same-origin";
    return next(http);
});
if (!app.Environment.IsDevelopment())
    app.UseHsts();
app.UseStaticFiles();
// Adresse réservée aux formulaires, lue : page réaffichée après un refus puis rechargée, au retour du réseau notamment
// (ANO-125). L'accueil plutôt qu'une page vide.
app.UseStatusCodePages(context =>
{
    var http = context.HttpContext;
    if (http.Response.StatusCode == StatusCodes.Status405MethodNotAllowed && HttpMethods.IsGet(http.Request.Method))
        http.Response.Redirect("/");
    return Task.CompletedTask;
});
app.UseRouting();
app.Use(async (http, next) =>
{
    var path = http.Request.Path;
    if (path.StartsWithSegments("/health") || path.StartsWithSegments("/setup")
        || await http.RequestServices.GetRequiredService<InstanceState>()
            .IsInitializedAsync(http.RequestServices.GetRequiredService<HomeOpsDbContext>(), http.RequestAborted))
        await next(http);
    else
        http.Response.Redirect("/setup");
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready").AllowAnonymous();
app.MapControllers();
app.Run();

public partial class Program;
