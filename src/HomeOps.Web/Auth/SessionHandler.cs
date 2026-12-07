using System.Security.Claims;
using System.Text.Encodings.Web;
using HomeOps.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace HomeOps.Web.Auth;

public static class Schemes
{
    public const string Admin = "Admin";
    public const string Kiosk = "Kiosk";
}

public sealed class SessionSchemeOptions : AuthenticationSchemeOptions
{
    public PrincipalType PrincipalType { get; set; }
}

/// <summary>
/// Route d'actualisation automatique (vue d'ensemble, kiosque) : elle ne compte pas comme une activité, même si le navigateur
/// porte aussi le cookie administrateur, sans quoi un onglet resté ouvert garderait la session administrateur au-delà de
/// 30 min d'inactivité (DEC03).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class BackgroundRefreshAttribute : Attribute;

/// <summary>Principal et cookie distincts pour l'administrateur et le kiosque (REQ-A08).</summary>
public sealed class SessionHandler(IOptionsMonitor<SessionSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, Sessions sessions)
    : AuthenticationHandler<SessionSchemeOptions>(options, logger, encoder)
{
    public const string StartedClaim = "homeops:session_started";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var touch = Context.GetEndpoint()?.Metadata.GetMetadata<BackgroundRefreshAttribute>() is null;
        var session = await sessions.FindValidAsync(Context, Options.PrincipalType, touch, Context.RequestAborted);
        if (session is null) return AuthenticateResult.NoResult();
        Claim[] claims = [new(ClaimTypes.Role, Scheme.Name), new(StartedClaim, session.CreatedAt.ToString("O"))];
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (Request.Path.StartsWithSegments("/api"))
            Response.StatusCode = StatusCodes.Status401Unauthorized;
        else if (Options.PrincipalType == PrincipalType.Kiosk)
            Response.Redirect("/kiosk/activate");
        else
            Response.Redirect("/auth/login?returnUrl=" + Uri.EscapeDataString(
                HttpMethods.IsGet(Request.Method) ? Request.Path + Request.QueryString : "/"));
        return Task.CompletedTask;
    }
}
