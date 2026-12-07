using System.Security.Cryptography;
using HomeOps.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Auth;

/// <summary>Sessions serveur (spec §5.1) : le cookie porte un jeton aléatoire, la base n'en garde que l'empreinte.</summary>
public sealed class Sessions(HomeOpsDbContext db, Secrets secrets, TimeProvider clock)
{
    public static readonly TimeSpan AdminIdle = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan AdminLifetime = TimeSpan.FromHours(12);
    public static readonly TimeSpan KioskLifetime = TimeSpan.FromDays(30);
    private static readonly TimeSpan ActivityWriteInterval = TimeSpan.FromMinutes(1);

    public static string CookieName(PrincipalType type) =>
        type == PrincipalType.Admin ? "__Host-HomeOps-Admin" : "__Host-HomeOps-Kiosk";

    public async Task StartAsync(HttpContext http, PrincipalType type, DateTimeOffset now, CancellationToken ct)
    {
        var token = RandomNumberGenerator.GetBytes(32);
        var absolute = now + (type == PrincipalType.Admin ? AdminLifetime : KioskLifetime);
        db.AuthSessions.Add(new AuthSession
        {
            IdHash = SHA256.HashData(token),
            PrincipalType = type,
            AdminAccountId = type == PrincipalType.Admin ? (short)1 : null,
            CredentialVersion = type == PrincipalType.Kiosk ? secrets.KioskVersion() : null,
            CreatedAt = now,
            LastSeenAt = now,
            ExpiresAt = type == PrincipalType.Admin ? now + AdminIdle : absolute,
            AbsoluteExpiresAt = absolute,
        });
        await db.SaveChangesAsync(ct);
        http.Response.Cookies.Append(CookieName(type), WebEncoders.Base64UrlEncode(token), new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            IsEssential = true,
            Expires = type == PrincipalType.Kiosk ? absolute : null,
        });
    }

    /// <summary>Session valide ; une activité de l'administrateur repousse son inactivité, pas une actualisation automatique (touch).</summary>
    public async Task<AuthSession?> FindValidAsync(HttpContext http, PrincipalType type, bool touch, CancellationToken ct)
    {
        if (Hash(http, type) is not { } hash) return null;
        var now = clock.GetUtcNow();
        var session = await db.AuthSessions.AsNoTracking()
            .SingleOrDefaultAsync(s => s.IdHash == hash && s.PrincipalType == type, ct);
        if (session is null || session.RevokedAt is not null || now >= session.ExpiresAt) return null;
        if (type == PrincipalType.Kiosk && session.CredentialVersion != secrets.KioskVersion()) return null;

        if (touch && type == PrincipalType.Admin && now - session.LastSeenAt >= ActivityWriteInterval)
        {
            var expires = now + AdminIdle < session.AbsoluteExpiresAt ? now + AdminIdle : session.AbsoluteExpiresAt;
            await db.AuthSessions.Where(s => s.IdHash == hash)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSeenAt, now).SetProperty(s => s.ExpiresAt, expires), ct);
        }
        return session;
    }

    public async Task EndAsync(HttpContext http, PrincipalType type, CancellationToken ct)
    {
        if (Hash(http, type) is { } hash)
        {
            var now = clock.GetUtcNow();
            await db.AuthSessions.Where(s => s.IdHash == hash && s.RevokedAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedAt, now), ct);
        }
        http.Response.Cookies.Delete(CookieName(type), new CookieOptions { Secure = true, Path = "/" });
    }

    public Task RevokeAdminSessionsAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.AuthSessions.Where(s => s.PrincipalType == PrincipalType.Admin && s.RevokedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedAt, now), ct);
    }

    private static byte[]? Hash(HttpContext http, PrincipalType type)
    {
        var value = http.Request.Cookies[CookieName(type)];
        if (string.IsNullOrEmpty(value)) return null;
        try
        {
            var token = WebEncoders.Base64UrlDecode(value);
            return token.Length == 32 ? SHA256.HashData(token) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
