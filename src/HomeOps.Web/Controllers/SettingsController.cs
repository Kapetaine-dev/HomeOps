using HomeOps.Data;
using HomeOps.Data.Monitoring;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Controllers;

/// <summary>Réglages (spec §12.1, REG-01 à REG-04) : destinataire, courriel de test, défauts des sondes, fuseau et animations.</summary>
[Route("settings")]
public sealed class SettingsController(HomeOpsDbContext db, TimeProvider clock, SmtpSettings smtp) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(string? notice, string? error, CancellationToken ct)
    {
        var s = await db.InstanceSettings.AsNoTracking().SingleAsync(ct);
        var form = new SettingsForm
        {
            NotificationEmail = s.NotificationEmail, Timezone = s.Timezone, ReduceMotion = s.ReduceMotion, DefaultIntervalSeconds = s.DefaultIntervalSeconds,
            DefaultTimeoutSeconds = s.DefaultTimeoutSeconds, DefaultFailThreshold = s.DefaultFailThreshold, DefaultSuccessThreshold = s.DefaultSuccessThreshold,
            TlsWarningDays = s.TlsWarningDays, Version = s.Version,
        };
        return View(await PageAsync(form, ct) with
        {
            Notice = notice switch
            {
                "saved" => "Réglages enregistrés. Les défauts s'appliquent aux prochaines sondes ; les sondes existantes gardent les leurs.",
                "test-queued" => "Courriel de test demandé : son état d'envoi s'affiche ci-dessous.",
                _ => null,
            },
            Error = error switch
            {
                "no-recipient" => "Enregistrez d'abord un destinataire.",
                "too-soon" => "Un seul courriel de test par minute : réessayez dans un instant.",
                _ => null,
            },
        });
    }

    /// <summary>Enregistre les réglages, contrôlés par xmin : une modification concurrente n'est jamais écrasée.</summary>
    [HttpPost("")]
    public async Task<IActionResult> Save(SettingsForm form, CancellationToken ct)
    {
        var email = string.IsNullOrWhiteSpace(form.NotificationEmail) ? null : form.NotificationEmail.Trim();
        if (email is not null && !SmtpSettings.IsAddress(email))
            ModelState.AddModelError(nameof(form.NotificationEmail), "Indiquez une adresse électronique seule, sans nom ni retour à la ligne.");
        var zone = form.Timezone?.Trim() ?? "";
        if (zone.Length is < 1 or > 64 || !TimeZoneInfo.TryConvertIanaIdToWindowsId(zone, out _) || !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
            ModelState.AddModelError(nameof(form.Timezone), "Indiquez un fuseau IANA, par exemple Europe/Paris.");
        void Bounded(int? value, int min, int max, string field, string message)
        {
            if (value is null || value < min || value > max)
                ModelState.AddModelError(field, message);
        }
        Bounded(form.DefaultIntervalSeconds, 30, 3_600, nameof(form.DefaultIntervalSeconds), "L'intervalle doit être compris entre 30 et 3600 secondes.");
        Bounded(form.DefaultTimeoutSeconds, 1, Math.Min(15, (form.DefaultIntervalSeconds ?? 16) - 1), nameof(form.DefaultTimeoutSeconds),
            "Le délai doit être compris entre 1 et 15 secondes, et inférieur à l'intervalle.");
        Bounded(form.DefaultFailThreshold, 1, 10, nameof(form.DefaultFailThreshold), "Le seuil d'échecs doit être compris entre 1 et 10.");
        Bounded(form.DefaultSuccessThreshold, 1, 10, nameof(form.DefaultSuccessThreshold), "Le seuil de réussites doit être compris entre 1 et 10.");
        Bounded(form.TlsWarningDays, 1, 90, nameof(form.TlsWarningDays), "Le seuil d'avertissement doit être compris entre 1 et 90 jours.");
        if (!ModelState.IsValid)
            return await EditViewAsync(form, conflict: false, ct);

        var settings = await db.InstanceSettings.SingleAsync(ct);
        db.Entry(settings).Property(s => s.Version).OriginalValue = form.Version;
        (settings.NotificationEmail, settings.Timezone, settings.ReduceMotion) = (email, zone, form.ReduceMotion);
        (settings.DefaultIntervalSeconds, settings.DefaultTimeoutSeconds) = (form.DefaultIntervalSeconds!.Value, form.DefaultTimeoutSeconds!.Value);
        (settings.DefaultFailThreshold, settings.DefaultSuccessThreshold) = ((short)form.DefaultFailThreshold!.Value, (short)form.DefaultSuccessThreshold!.Value);
        settings.TlsWarningDays = (short)form.TlsWarningDays!.Value;
        Audit.Add(db, clock, ActorType.Admin, "settings.update", AuditOutcome.Success, HttpContext.TraceIdentifier);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await EditViewAsync(form, conflict: true, ct);
        }
        return Redirect("/settings?notice=saved");
    }

    /// <summary>
    /// Courriel de test identifié TEST, un par minute au plus (REQ-N04) : la ligne des réglages, verrouillée, sérialise les
    /// demandes. L'écran distingue demande acceptée, message accepté par le relais et réception, que seul le destinataire confirme.
    /// </summary>
    [HttpPost("email-test")]
    public async Task<IActionResult> EmailTest(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM instance_settings WHERE id = 1 FOR UPDATE", ct);
        if (await db.InstanceSettings.Select(s => s.NotificationEmail).SingleAsync(ct) is null)
            return Redirect("/settings?error=no-recipient");
        var now = clock.GetUtcNow();
        var since = now - Outbox.TestSpacing;
        if (await db.Notifications.AnyAsync(n => n.Type == NotificationType.Test && n.CreatedAt > since, ct))
            return Redirect("/settings?error=too-soon");
        await db.EnqueueAsync(NotificationType.Test, $"test:{Guid.CreateVersion7()}", now, ct);
        Audit.Add(db, clock, ActorType.Admin, "settings.email-test", AuditOutcome.Success, HttpContext.TraceIdentifier);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Redirect("/settings?notice=test-queued");
    }

    /// <summary>
    /// Choix global du thème, réservé à l'admin connecté (spec §12.5, REQ-U08) et appliqué aussi au kiosque.
    /// Changement et audit dans le même enregistrement, contrôlé par xmin.
    /// </summary>
    [HttpPost("theme")]
    public async Task<IActionResult> Theme(Theme? theme, string? returnUrl, CancellationToken ct)
    {
        if (theme is not { } chosen || !Enum.IsDefined(chosen))
            return BadRequest();
        var settings = await db.InstanceSettings.SingleAsync(ct);
        if (settings.ThemeDefault != chosen)
        {
            settings.ThemeDefault = chosen;
            Audit.Add(db, clock, ActorType.Admin, "settings.theme", AuditOutcome.Success, HttpContext.TraceIdentifier);
            await db.SaveChangesAsync(ct);
        }
        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl : "/");
    }

    private async Task<SettingsPage> PageAsync(SettingsForm form, CancellationToken ct)
    {
        var lastTest = await db.Notifications.AsNoTracking().Where(n => n.Type == NotificationType.Test).OrderByDescending(n => n.CreatedAt)
            .FirstOrDefaultAsync(ct);
        return new SettingsPage(form, smtp, lastTest, await db.IsFailingAsync(clock.GetUtcNow(), ct), await db.ZoneAsync(ct));
    }

    private async Task<ViewResult> EditViewAsync(SettingsForm form, bool conflict, CancellationToken ct)
    {
        Response.StatusCode = conflict ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
        return View("Index", await PageAsync(form, ct) with { Conflict = conflict });
    }
}
