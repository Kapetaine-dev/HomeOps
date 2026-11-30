using System.Threading.RateLimiting;
using HomeOps.Data;
using HomeOps.Web;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

services.Configure<HomeOpsOptions>(builder.Configuration.GetSection(HomeOpsOptions.Section));
services.AddDbContext<HomeOpsDbContext>((provider, options) =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    var connectionString = configuration.GetConnectionString("HomeOps")
        ?? throw new InvalidOperationException("ConnectionStrings:HomeOps n'est pas configurée.");
    HomeOpsDbContext.Configure(options, HomeOpsDbContext.ConnectionString(
        connectionString, provider.GetRequiredService<IOptions<HomeOpsOptions>>().Value.DatabasePasswordFile));
});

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
services.AddControllersWithViews(o => o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));

var app = builder.Build();

if (args is [AdminRecovery.Command])
{
    Environment.ExitCode = await AdminRecovery.RunFromConsoleAsync(app.Services);
    return;
}

app.UseStaticFiles();
app.UseRouting();
app.Use(async (http, next) =>
{
    var initialized = await http.RequestServices.GetRequiredService<InstanceState>()
        .IsInitializedAsync(http.RequestServices.GetRequiredService<HomeOpsDbContext>(), http.RequestAborted);
    if (initialized || http.Request.Path.StartsWithSegments("/setup"))
        await next(http);
    else
        http.Response.Redirect("/setup");
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();

public partial class Program;
