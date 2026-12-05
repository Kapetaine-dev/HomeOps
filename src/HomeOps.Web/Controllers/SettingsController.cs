using HomeOps.Data;
using HomeOps.Data.Energy;
using HomeOps.Data.Monitoring;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Controllers;

/// <summary>
/// Réglages (spec §12.1, §12.4, REG-01 à REG-04, ENE-01) : destinataire, courriel de test, défauts des sondes, fuseau,
/// animations et source énergétique.
/// </summary>
[Route("settings")]
public sealed partial class SettingsController(HomeOpsDbContext db, TimeProvider clock, SmtpSettings smtp, EnergySettings energy,
    IDataProtectionProvider keys) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(string? notice, string? error, CancellationToken ct)
    {
        var page = await PageAsync(await FormAsync(ct), ct);
        return View(page with
        {
            Notice = notice switch
            {
                "saved" => "Réglages enregistrés. Les défauts s'appliquent aux prochaines sondes ; les sondes existantes gardent les leurs.",
                "test-queued" => "Courriel de test demandé : son état d'envoi s'affiche ci-dessous.",
                _ => null,
            },
            Energy = page.Energy with
            {
                Notice = notice switch
                {
                    "energy-saved" => "Configuration énergétique enregistrée : la prise est lue toutes les 60 secondes.",
                    "energy-created" => "Prise enregistrée : son historique démarre ici ; celui d'une prise précédente reste séparé.",
                    "energy-disabled" => "Suivi énergétique désactivé : plus aucune lecture, l'historique est conservé.",
                    _ => null,
                },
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
        ModelState.ProbeTiming("Default", form.DefaultIntervalSeconds, form.DefaultTimeoutSeconds, form.DefaultFailThreshold,
            form.DefaultSuccessThreshold, Validation.Interval);
        if (form.TlsWarningDays is not (>= 1 and <= 90))
            ModelState.AddModelError(nameof(form.TlsWarningDays), "Le seuil d'avertissement doit être compris entre 1 et 90 jours.");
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

    private async Task<SettingsForm> FormAsync(CancellationToken ct)
    {
        var s = await db.InstanceSettings.AsNoTracking().SingleAsync(ct);
        return new SettingsForm
        {
            NotificationEmail = s.NotificationEmail, Timezone = s.Timezone, ReduceMotion = s.ReduceMotion, DefaultIntervalSeconds = s.DefaultIntervalSeconds,
            DefaultTimeoutSeconds = s.DefaultTimeoutSeconds, DefaultFailThreshold = s.DefaultFailThreshold, DefaultSuccessThreshold = s.DefaultSuccessThreshold,
            TlsWarningDays = s.TlsWarningDays, Version = s.Version,
        };
    }

    /// <summary>Page des réglages ; la carte Énergie reprend la saisie fournie, sinon la configuration enregistrée.</summary>
    private async Task<SettingsPage> PageAsync(SettingsForm form, CancellationToken ct, EnergyForm? energyForm = null)
    {
        var lastTest = await db.Notifications.AsNoTracking().Where(n => n.Type == NotificationType.Test).OrderByDescending(n => n.CreatedAt)
            .FirstOrDefaultAsync(ct);
        var source = await db.LatestAsync(ct);
        var reading = source is null ? null : await db.EnergyReadings.AsNoTracking().Where(r => r.SourceId == source.Id)
            .OrderByDescending(r => r.ObservedAt).FirstOrDefaultAsync(ct);
        return new SettingsPage(form, smtp, lastTest, await db.IsFailingAsync(clock.GetUtcNow(), ct), await db.ZoneAsync(ct),
            new EnergyCard(energyForm ?? EnergyForm.From(source), energy.Kind, source, reading));
    }

    private async Task<ViewResult> EditViewAsync(SettingsForm form, bool conflict, CancellationToken ct)
    {
        Response.StatusCode = conflict ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
        return View("Index", await PageAsync(form, ct) with { Conflict = conflict });
    }
}
